"""Local file transport. Only the optional probe owner opens the combat pipe."""
from pathlib import Path
import json
from time import monotonic, monotonic_ns, sleep, time, time_ns
import os
import re
import sys
from uuid import uuid4
import warnings


def offline_only(event, args):
    # multiprocessing uses Windows handles and named pipes, never IP sockets.
    if event.startswith("socket."):
        raise PermissionError("战斗顾问只允许本机管道通信。")


if "--portable" in sys.argv or os.environ.get("DD2_ADVISOR_PORTABLE_CHILD") == "1":
    sys.addaudithook(offline_only)

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "windows-mcp"))
from probe_pipe import PROBE_VERSION as SERVICE_VERSION, OwnedFile, ProbeCache, is_observation_output, newest_packet, reader_slot, shared_read

from protocol import MAX_SIZE, decode, encode


def read_context(folder):
    try:
        with shared_read(newest_packet(folder / "context.json", "context")) as stream:
            data = stream.read(MAX_SIZE + 1)
            age = time() - os.fstat(stream.fileno()).st_mtime
        row = decode(data)
        if row["type"] == "context" and -0.25 <= age <= 1:
            return row
    except (OSError, ValueError, RecursionError):
        pass
    return None


def identity(context):
    return (context["session"], context["epoch"], context["key"]) if context else None


def publish(folder, context, result, output=None):
    envelope = {k: context[k] for k in ("v", "session", "epoch", "key", "ping", "fingerprint") if k in context}
    try:
        data = encode({**result, **envelope})
    except ValueError:
        if result.get("type") != "advice":
            raise
        result = {"type": "blocked", "reason": "incomplete_state",
                  **({"job": result["job"]} if "job" in result else {})}
        data = encode({**result, **envelope})
    (output if output is not None else OwnedFile(folder / "advice.json")).publish(data)
    return result


def lost_source(request, context, frame):
    return request is not None and request == identity(context) and frame is None


def service_status(runtime, probe_connected):
    if runtime == "invalid":
        return "runtime_mismatch"
    if probe_connected:
        return "connected" if runtime == "ready" else "worker_restarting"
    return "connecting"


def watch_probe(cache, stop, connected, disconnected, pipe_name):
    if pipe_name is None:
        cache.watch(stop, connected=connected, disconnected=disconnected)
        return
    opener = Path(r"\\.\pipe") / pipe_name
    while not stop.is_set():
        with reader_slot("Local\\" + pipe_name) as acquired:
            if acquired:
                cache._watch_owned(stop, opener.open, connected, disconnected)
                return
        stop.wait(.5)


class RedirectedOutput(OSError):
    pass


def serve(folder, root, observation, localization, read_probe=False, record_path=None, alive=None, game_pid=None,
          native_folder=None, execution_speed_boost=True, supervised=False, rules=None, strategy_receipt=None,
          probe_pipe=None, record_mode="detailed", versions=None, exports=None):
    from multiprocessing import Pipe, Process
    from threading import Event, Thread
    from observation import ObservationFile
    from record import Record, battle_path, mark_summary_closed, prune_summaries
    from worker import run

    if read_probe and (observation != folder / "observation.json" or not is_observation_output(observation)):
        raise ValueError("probe writer must use DD2Advisor/live/<game PID>/observation.json")
    if folder.resolve() != folder.absolute():
        raise RedirectedOutput("redirected output directory")
    folder.mkdir(parents=True, exist_ok=True)
    if os.path.lexists(folder / "advice.json"):
        warnings.warn("Existing advice.json was left untouched; this service uses a new instance file",
                      stacklevel=2)
    source = ObservationFile(observation)
    output = OwnedFile(folder / f"advice-{uuid4().hex}.json", atomic_replace=True)
    service = OwnedFile(folder / f"service-{uuid4().hex}.json", atomic_replace=True) if native_folder else None
    link = Event()
    next_heartbeat = 0
    restart_after = 0
    first_link = monotonic() + 120 if supervised else None
    worker_failures = 0
    runtime = None
    record = Record(record_path, mode=record_mode) if record_path and record_mode != "off" else None
    stop = Event()
    history = None
    if native_folder is not None:
        from journal import Journal
        from advisor_read_channel import prune_results
        prune_results(native_folder)
        history = Journal(native_folder, record_path, stop, mode=record_mode, versions=versions)
        history.start()
    evidence = None
    summary_archive = None
    if exports is not None:
        from evidence_bridge import EvidenceBridge

        def stop_writing():
            if record:
                record.close()
            if history:
                history.stop_recording()
            return [record.identity if record else None, history.identity if history else None]

        archive = Path(os.environ["LOCALAPPDATA"]) / "DD2Advisor/recordings"
        prune_summaries(archive, record_path)
        if record_mode == "summary" and record is not None and not record.closed:
            summary_archive = archive
        evidence = EvidenceBridge(folder, record_path, *exports, stop_writing, archive_root=archive,
                                  localization=localization)
    next_evidence_poll = 0
    cache = None
    disconnected_at = seen_disconnect = 0
    ready_announced = False
    if read_probe and (alive is None or alive()):
        cache = ProbeCache()
        cache.mirror = str(observation)
        verify = probe_connection(game_pid) if game_pid else None

        def connected(stream):
            if verify:
                verify(stream)
            link.set()

        def disconnected():
            nonlocal disconnected_at
            link.clear()
            disconnected_at = time_ns() // 1_000_000

        Thread(target=watch_probe, args=(cache, stop, connected, disconnected, probe_pipe),
               daemon=True).start()

    process = connection = None
    request = job = result = last_reply = last_record = None
    generation = 0
    job_stamp = 0
    revoked = None
    revoked_job = 0
    revoked_ping = None
    abandoned_since = None
    finished = 0
    output_warned = False
    journal_metadata = {}

    def stop_worker():
        nonlocal runtime
        runtime = None
        if process is not None:
            if process.is_alive():
                process.terminate()
            process.join()
            process.close()
            connection.close()

    try:
        while alive is None or alive():
            if evidence and monotonic() >= next_evidence_poll:
                evidence.poll()
                next_evidence_poll = monotonic() + .2
            if first_link is not None:
                if link.is_set():
                    first_link = None
                elif monotonic() >= first_link:
                    raise RuntimeError("Advisor did not attach to the game probe")
            context = read_context(folder)
            frame = source.read()
            if cache and (not link.is_set() or (frame and
                         frame["advisor_snapshot"].get("received_at_ms", 0) <= disconnected_at)):
                frame = None
            disconnected = seen_disconnect != disconnected_at
            seen_disconnect = disconnected_at
            if history and frame:
                history.observe(frame)
            if not context:
                frame = None
            if (not frame or frame["turn_key"] != context["key"]
                    or (context.get("fingerprint") is not None and frame.get("fingerprint") != context["fingerprint"])):
                frame = None
            address = identity(context) if frame else None
            now = monotonic()
            if lost_source(request, context, frame) or (disconnected and request and request == identity(context)):
                revoked = request
                revoked_job = job_stamp
            if revoked is not None:
                if identity(context) != revoked:
                    revoked = None
                    revoked_ping = None
                else:
                    address = None
                    if revoked_ping != context["ping"]:
                        try:
                            publish(folder, context, {"type": "revoke", "job": revoked_job}, output)
                            revoked_ping = context["ping"]
                        except OSError:
                            pass
            if request != address:
                journal_metadata = {}
                if not address and not revoked:
                    try:
                        output.clear()
                    except OSError:
                        pass
                if record and request:
                    record.note(generation, {"type": "revoke"})
                request, result, last_reply = address, None, None
                last_record = None
                generation += 1
                if address:
                    # QPC is system-wide on the supported Windows Python runtime.
                    job_stamp = max(job_stamp + 1, monotonic_ns())
                    result = {"type": "pending"}
                if job and abandoned_since is None:
                    abandoned_since = now
            if job and abandoned_since is not None and now - abandoned_since >= 0.5:
                stop_worker()
                process = connection = job = None
                abandoned_since = None
            if connection:
                try:
                    if not process.is_alive():
                        raise EOFError
                    while connection.poll():
                        reply, row = connection.recv()
                        if row["type"] == "advice_metadata":
                            if reply == generation:
                                journal_metadata = row["metadata"]
                            continue
                        if row["type"] == "record_turn_evidence":
                            if history:
                                history.record_turn_evidence(row["turn"], row["ages"], row["context"])
                            continue
                        if row["type"] == "memory":
                            if history:
                                history.remember(row["battle"], row["value"], row["turn"], row["reservation"])
                            continue
                        if row["type"] == "runtime":
                            runtime = row["status"]
                            if supervised and strategy_receipt is not None and runtime == "invalid":
                                raise ValueError("顾问的策略或游戏规则无法加载。")
                            next_heartbeat = 0
                            continue
                        terminal = row["type"] == "blocked" or row.get("stage") == "final"
                        if reply == generation:
                            result = row
                            if terminal:
                                finished = generation
                        if terminal:
                            job = None
                            abandoned_since = None
                            worker_failures = 0
                except (EOFError, OSError):
                    worker_failures += 1
                    stop_worker()
                    process = connection = job = None
                    abandoned_since = None
                    next_heartbeat = 0
                    try:
                        output.clear()
                    except OSError:
                        pass
                    result = {"type": "blocked", "reason": "worker_unavailable"}
                    finished = generation
                    restart_after = now + 1
            if (process is None and now >= restart_after
                    and (service or (address and not job and finished != generation))):
                if supervised and worker_failures >= 4:
                    raise RuntimeError("Advisor compute worker repeatedly exited")
                parent, child = Pipe()
                candidate = Process(target=run, args=(child, root, localization, native_folder,
                                                       execution_speed_boost, rules, strategy_receipt, record_mode),
                                    daemon=True)
                try:
                    candidate.start()
                except OSError:
                    worker_failures += 1
                    parent.close()
                    result = {"type": "blocked", "reason": "worker_unavailable"}
                    finished = generation
                    restart_after = now + 1
                else:
                    process, connection = candidate, parent
                    print(f"Advisor compute PID: {candidate.pid}", flush=True)
                finally:
                    child.close()
            if service and now >= next_heartbeat:
                status = service_status(runtime, link.is_set() or (not read_probe and frame))
                if status == "connected" and not ready_announced:
                    print("Advisor runtime and probe ready", flush=True)
                    ready_announced = True
                try:
                    service.publish(json.dumps({"version": SERVICE_VERSION, "status": status,
                                                "pulse_ms": time_ns() // 1_000_000,
                                                "recording": ("error" if record.handle.closed else "active") if record and not (evidence and evidence.record is None) else "disabled"}).encode("ascii"))
                except OSError:
                    pass
                next_heartbeat = now + .4
            if address and not job and finished != generation:
                if connection is not None:
                    try:
                        if history:
                            frame = {**frame, **history.memory(frame)}
                        connection.send((generation, frame))
                        job = generation
                        result = {"type": "pending"}
                    except (OSError, EOFError):
                        worker_failures += 1
                        stop_worker()
                        process = connection = job = None
                        result = {"type": "blocked", "reason": "worker_unavailable"}
                        finished = generation
            reply_key = (context["ping"], result) if address and result else None
            if reply_key is not None and reply_key != last_reply:
                try:
                    sent = publish(folder, context, {**result, "job": job_stamp}, output)
                    if result["type"] == "advice" and sent["type"] == "blocked":
                        result = {k: v for k, v in sent.items() if k != "job"}
                        reply_key = (context["ping"], result)
                        journal_metadata = {}
                    last_reply = reply_key
                    if result != last_record:
                        if history:
                            history.advice(frame, result, **(journal_metadata if result.get("stage") == "final" else {}))
                        if record:
                            record.note(generation, result)
                        last_record = result
                except OSError as error:
                    if not output_warned:
                        warnings.warn(f"Advisor output retained or unavailable: {error}", stacklevel=2)
                        output_warned = True
            sleep(.05)
    finally:
        stop.set()
        if evidence:
            evidence.close()
        stop_worker()
        if history:
            history.join()
        if cache:
            cache.close_mirror()
        if record:
            if request:
                record.note(generation, {"type": "revoke"})
            record.close()
            if summary_archive is not None:
                battle_owner = history.identity if history else None
                if history and history.write_status == "disabled" and not battle_path(record_path).exists():
                    battle_owner = None
                mark_summary_closed(summary_archive, record_path, record.identity, battle_owner)
        if service:
            try:
                service.clear()
            except OSError:
                pass
        for _ in range(3):
            try:
                output.clear()
                break
            except OSError:
                sleep(.05)


def probe_connection(pid):
    """Verify the existing pipe handle belongs to the selected game process."""
    import ctypes
    import msvcrt
    from ctypes import wintypes

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    get_pid = kernel.GetNamedPipeServerProcessId
    get_pid.argtypes = (wintypes.HANDLE, ctypes.POINTER(wintypes.ULONG))
    get_pid.restype = wintypes.BOOL
    reported = False

    def connected(source):
        nonlocal reported
        server = wintypes.ULONG()
        if not get_pid(msvcrt.get_osfhandle(source.fileno()), ctypes.byref(server)) or server.value != pid:
            raise OSError("Combat probe pipe is not owned by the bound game")
        if not reported:
            print(f"Advisor connected to combat probe for PID {pid}", flush=True)
            reported = True
    return connected


def attach_game(pid, folder=None):
    """Keep a Windows process handle so a recycled PID cannot keep the service alive."""
    import ctypes
    from ctypes import wintypes

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenProcess.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
    kernel.OpenProcess.restype = wintypes.HANDLE
    kernel.WaitForSingleObject.argtypes = (wintypes.HANDLE, wintypes.DWORD)
    kernel.WaitForSingleObject.restype = wintypes.DWORD
    kernel.CloseHandle.argtypes = (wintypes.HANDLE,)
    handle = kernel.OpenProcess(0x101000, False, pid)
    if not handle:
        raise OSError(ctypes.get_last_error(), "Cannot attach to game process")
    if folder is not None:
        times = [wintypes.FILETIME() for _ in range(4)]
        kernel.GetProcessTimes.argtypes = (wintypes.HANDLE,) + (ctypes.POINTER(wintypes.FILETIME),) * 4
        if not kernel.GetProcessTimes(handle, *(ctypes.byref(value) for value in times)):
            error = ctypes.get_last_error()
            kernel.CloseHandle(handle)
            raise OSError(error, "Cannot identify game process creation time")
        created = (times[0].dwHighDateTime << 32) | times[0].dwLowDateTime
        if Path(folder).name != f"{pid}-{created}":
            kernel.CloseHandle(handle)
            raise ValueError("Exchange directory must match game PID and start time")
    return lambda: kernel.WaitForSingleObject(handle, 0) == 0x102, lambda: kernel.CloseHandle(handle)


def own_worker_tree():
    """The broker owns a non-inheritable job handle; hard exit closes it."""
    import ctypes
    from ctypes import wintypes as w

    class BasicLimits(ctypes.Structure):
        _fields_ = [("process_time", ctypes.c_longlong), ("job_time", ctypes.c_longlong),
                    ("flags", w.DWORD), ("min_ws", ctypes.c_size_t), ("max_ws", ctypes.c_size_t),
                    ("processes", w.DWORD), ("affinity", ctypes.c_size_t),
                    ("priority", w.DWORD), ("scheduling", w.DWORD)]

    class Limits(ctypes.Structure):
        _fields_ = [("basic", BasicLimits), ("io", ctypes.c_ulonglong * 6),
                    ("memory", ctypes.c_size_t * 4)]

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateJobObjectW.argtypes = (ctypes.c_void_p, w.LPCWSTR)
    kernel.CreateJobObjectW.restype = w.HANDLE
    kernel.GetCurrentProcess.restype = w.HANDLE
    kernel.SetInformationJobObject.argtypes = (w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.DWORD)
    kernel.AssignProcessToJobObject.argtypes = (w.HANDLE, w.HANDLE)
    kernel.CloseHandle.argtypes = (w.HANDLE,)
    job = kernel.CreateJobObjectW(None, None)
    if not job:
        raise ctypes.WinError(ctypes.get_last_error())
    limits = Limits()
    limits.basic.flags = 0x2000  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    if (not kernel.SetInformationJobObject(job, 9, ctypes.byref(limits), ctypes.sizeof(limits))
            or not kernel.AssignProcessToJobObject(job, kernel.GetCurrentProcess())):
        error = ctypes.get_last_error()
        kernel.CloseHandle(job)
        raise ctypes.WinError(error)
    return job


def own_service(instance):
    """A broker holds this per-game mutex until Windows tears down the process."""
    import ctypes
    from ctypes import wintypes as w

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateMutexW.argtypes = (ctypes.c_void_p, w.BOOL, w.LPCWSTR)
    kernel.CreateMutexW.restype = w.HANDLE
    kernel.CloseHandle.argtypes = (w.HANDLE,)
    ctypes.set_last_error(0)
    handle = kernel.CreateMutexW(None, True, f"Local\\DD2AdvisorBroker-{instance}")
    error = ctypes.get_last_error()
    if not handle:
        raise ctypes.WinError(error)
    if error == 183:  # ERROR_ALREADY_EXISTS
        kernel.CloseHandle(handle)
        raise RuntimeError("An Advisor service already owns this game")
    return handle


if __name__ == "__main__":
    import argparse
    class ServiceParser(argparse.ArgumentParser):
        def error(self, message):
            self.exit(3, f"顾问服务启动失败：{message}\n")

    parser = ServiceParser(description=__doc__)
    parser.add_argument("--folder", type=Path, required=True)
    layout = parser.add_mutually_exclusive_group()
    layout.add_argument("--root", type=Path)
    layout.add_argument("--standalone", action="store_true")
    parser.add_argument("--rules", type=Path)
    parser.add_argument("--probe-pipe", help=argparse.SUPPRESS)
    parser.add_argument("--observation", type=Path)
    parser.add_argument("--game-dir", type=Path)
    parser.add_argument("--localization", type=Path, required=True, help="Game's Localization/Poedit directory.")
    parser.add_argument("--own-probe", action="store_true")
    lifetime = parser.add_mutually_exclusive_group(required=True)
    lifetime.add_argument("--game-pid", type=int)
    lifetime.add_argument("--stay-running", action="store_true")
    parser.add_argument("--record", type=Path, help="Create a new redacted local session log.")
    parser.add_argument("--record-mode", choices=("off", "summary", "detailed"))
    parser.add_argument("--delete-recording", type=Path)
    parser.add_argument("--system-execution-speed", action="store_true",
                        help="Leave Windows execution speed scheduling at its default.")
    parser.add_argument("--supervised", action="store_true")
    parser.add_argument("--portable", action="store_true")
    args = parser.parse_args()
    if args.portable:
        if not (args.standalone and args.game_pid and args.own_probe and args.supervised):
            parser.error("请从游戏内启动顾问。")
        # python.exe has no console when started by Unity.
        if sys.stdout is None:
            sys.stdout = open(os.devnull, "w")
    from worker import low_priority, reset_policy_environment
    reset_policy_environment()
    if args.portable:
        os.environ["DD2_ADVISOR_PORTABLE_CHILD"] = "1"
    low_priority()
    if args.delete_recording:
        from record import delete_recordings
        home = (Path(os.environ["LOCALAPPDATA"]) / "DD2Advisor/recordings").resolve()
        path = args.delete_recording.resolve()
        if (not re.fullmatch(r"\d+-\d+", args.folder.name) or
                path.parent not in (home / mode / args.folder.name for mode in ("summary", "detailed"))
                or not re.fullmatch(r"[0-9a-f]{32}\.events\.jsonl", path.name)):
            parser.error("请选择这个会话的顾问记录。")
        # Refuse while this broker owns the write handles. Keep the mutex until deletion completes.
        mutex = own_service(args.folder.name)
        delete_recordings(path)
        sys.exit(0)
    if args.probe_pipe and (not args.game_pid or not args.own_probe
                            or not re.fullmatch(r"dd2trainer-advisor-smoke-[0-9a-f]{32}", args.probe_pipe)):
        parser.error("隔离探针名称或进程无效。")
    release = Path(__file__).resolve().parents[1]
    root, receipt, versions = args.root or release, None, None
    if args.standalone:
        from strategy_contract import EXTENSION, MANIFEST, StrategyError, active_strategy
        try:
            root, receipt = active_strategy(release)
        except StrategyError as error:
            parser.exit(2, f"策略启动失败：{error}\n")
        if args.game_dir is None or args.rules is None:
            parser.error("缺少游戏目录或规则表目录。")
        assets = args.game_dir.resolve() / "Darkest Dungeon II_Data/StreamingAssets"
        for path, relative in ((args.rules, "Excel"), (args.localization, "Localization/Poedit")):
            expected = assets / relative
            if path.resolve() != expected or not expected.is_dir():
                parser.error("规则或语言文件必须位于当前游戏的 StreamingAssets 目录。")
        stable = json.loads((release / "manifest.json").read_bytes())
        strategy = json.loads((root / MANIFEST).read_bytes())
        versions = dict(advisor=stable.get("version"), protocol=stable.get("protocol"),
                        native_action=stable.get("nativeActionVersion"), probe=stable.get("probeMvid"),
                        game=stable.get("ironCrownSha256"), broker=stable.get("version"), worker=stable.get("version"),
                        simulator=strategy["files"][EXTENSION], strategy=receipt["version"])
    record_mode = args.record_mode or ("summary" if args.standalone else "detailed")
    exports = ((release / "logs", Path(os.environ["LOCALAPPDATA"]) / "DD2Advisor/service-logs/exports")
               if args.standalone else None)
    alive, close = (None, lambda: None) if args.stay_running else attach_game(args.game_pid, args.folder)
    try:
        if args.game_pid:
            # Keep this OS handle open until process teardown. No foreign process joins the job.
            try:
                service_mutex = own_service(args.folder.name)
            except RuntimeError:
                if args.portable:
                    sys.exit(10)
                raise
            worker_job = own_worker_tree()
        if args.portable:
            home = Path(os.environ["LOCALAPPDATA"]) / "DD2Advisor"
            exports = (home / "exports", home / "service-logs/exports")
        serve(args.folder, root, args.observation or args.folder / "observation.json",
              args.localization, args.own_probe, args.record, alive, args.game_pid,
              args.game_dir / "BepInEx/native-combat-action" if args.game_dir else None,
              execution_speed_boost=not args.system_execution_speed, supervised=args.supervised,
              rules=args.rules, strategy_receipt=receipt, probe_pipe=args.probe_pipe,
              record_mode=record_mode, versions=versions, exports=exports)
    except KeyboardInterrupt:
        pass
    except RedirectedOutput:
        parser.exit(4, "用户目录被重定向，无法写入顾问文件。\n")
    except ValueError as error:
        if args.portable:
            parser.exit(3, f"顾问服务启动失败：{error}\n")
        raise
    finally:
        close()
