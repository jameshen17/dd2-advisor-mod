namespace DD2Advisor
{
    // Keep the presentation strings together, including legacy UiStyle names used by the plugin.
    internal static partial class UiStyle
    {
        internal const string TitleText = "战斗顾问", SettingsText = "战斗顾问 v" + Version + " · 设置";
        internal const string Connected = "已就绪 · 等待战斗开始", Connecting = "连接中…";
        internal const string Disconnected = "连接断开", Reconnecting = "自动重连中，你可以照常出招";
        internal const string Fault = "版本不匹配", BattleFault = "版本不匹配";
        internal const string Waiting = "等待我方回合", Computing = "计算中…", Missing = "这一手没有建议";
        internal const string PartialMemory = "没看到这场开头，胜率仅供参考", Preview = "计算中…";
        internal const string Win = "胜率";
        internal const string AvoidRight = "右上会挡住敌人，这场先放左上";
        internal const string BattleSettings = "先暂停游戏，再打开设置";
        internal const string SettingsHelp = "改动自动保存，记录档位下次启动生效";
        internal const string Saved = "已保存", BadConfig = "设置文件读不出来，已用默认设置";
        internal const string NoRecordingConnection = "未连接";
        internal const string RecordingActive = "正在记录";

        internal static string PanelClosed(string key) { return "面板已隐藏，按 " + key + " 显示"; }

        internal static string SelfCheck(string connection, string failure)
        {
            if (failure != null || connection == "runtime_mismatch") return "有问题";
            return connection == "connected" ? "正常" : "等待连接";
        }

        internal static readonly string[] ModeLabels = { "关", "摘要", "详细" };
        internal static readonly string[] KeyNames = { "标记", "详情", "面板", "设置", "自动出招" };
        internal static readonly string[] Corners = { "左上（推荐）", "右上", "左下", "右下" };
    }

    internal static class UiText
    {
        internal const string ManualItem = "这一手要用道具，请先手动出招";
        internal const string Target = "目标";
        internal const string RankPrefix = " 号 ";
        internal const string Rank = " 号";
        internal const string Area = "范围内目标";
        internal const string Allies = "多名队友";
        internal const string Self = "自己";
        internal const string PositionSuffix = " 号位";
        internal const string Pass = "跳过这一手";
        internal const string Move = "换位";
        internal const string Use = "用 ";
        internal const string Item = "道具";
        internal const string Skill = "技能";
        internal const string FirstUse = "按 ";
        internal const string AutoGuide = " 开始自动出招，再按一次停止";
        internal const string Bundled = "随包版本";
        internal const string Dismiss = "知道了";
        internal const string ReviewHint = "打开详情可回看最近出招";
        internal const string Recent = "最近出招";
        internal const string AfterDuel = "选好后继续自动出招";
        internal const string PausedReason = "自动出招已暂停：";
        internal const string Press = "，按 ";
        internal const string Continue = " 继续";
        internal const string Manual = "，请手动出招";
        internal const string ErrorStreak = "连续两场出错，按 ";
        internal const string RecoverThisFight = " 打完这场后恢复";
        internal const string PlayNow = "，请自行出招";
        internal const string Ordinal = "第 ";
        internal const string Round = " 回合 · 按 ";
        internal const string TakeOver = " 接手";
        internal const string Duelist = "选一名决斗英雄";
        internal const string DuelistHint = "选血量足、没决斗过、打得到幻影的英雄";
        internal const string Paused = "自动出招已暂停";
        internal const string Reconnect = "连接断开，自动重连中，可照常游戏";
        internal const string ErrorStreakOutside = "连续两场出错，每场自动出招已暂停，进战斗按 ";
        internal const string RecoverOneFight = " 打完一场后恢复";
        internal const string EveryOn = "每场自动出招 开";
        internal const string SettingsSuffix = " 设置";
        internal const string Details = "详情";
        internal const string AutoPrefix = "自动出招 ";
        internal const string On = "开";
        internal const string Pause = "暂停";
        internal const string Off = "关";
        internal const string Alternate = "次选  ";
        internal const string RemainingHp = "战后血量 ";
        internal const string RemainingStress = "战后压力 ";
        internal const string DeathRisk = "阵亡风险 ";
        internal const string Simulate = "模拟 ";
        internal const string Times = " 次";
        internal const string Seconds = " 秒";
        internal const string CloseSuffix = " 关闭";
        internal const string Redirected = "用户目录被重定向，请检查本机应用数据目录";
        internal const string PatchMismatch = "打法补丁与当前版本不匹配，请移除补丁或重新解压整包";
        internal const string HideNotice = " · F8 隐藏";
        internal const string Display = "界面与显示";
        internal const string PanelPrefix = "面板 ";
        internal const string MarkPrefix = "标记 ";
        internal const string DetailsPrefix = "详情 ";
        internal const string Contrast = "高对比";
        internal const string Position = "位置";
        internal const string Size = "大小";
        internal const string Limit = "此位置最大 ";
        internal const string Auto = "自动出招";
        internal const string EveryFight = "每场自动出招";
        internal const string Items = "可用道具";
        internal const string Dwell = "每手停留";
        internal const string NoDelay = "不停留";
        internal const string ShortDelay = "2 秒";
        internal const string LongDelay = "4 秒";
        internal const string Shortcuts = "快捷键";
        internal const string NewKey = "按新键…";
        internal const string CancelKey = "按 Esc 或再点一次取消";
        internal const string ReservedKey = "F5、F6 是游戏按键，请换一个";
        internal const string ChooseKey = "点一项，再按新键";
        internal const string ConnectionHeading = "连接与版本";
        internal const string Launch = "随游戏启动";
        internal const string Connection = "连接";
        internal const string AdvisorVersion = "顾问版本";
        internal const string Check = "运行检查";
        internal const string PolicyVersion = "打法版本";
        internal const string RecordingState = "记录状态";
        internal const string ModeHelp = "档位在下次启动配套程序时生效";
        internal const string Confirm = "确认";
        internal const string Cancel = "取消";
        internal const string Recording = "战斗记录";
        internal const string Export = "导出问题记录";
        internal const string Delete = "删除记录";
        internal const string DetailedHelp = "详细记录含战斗初始状态，仅保存在本机";
        internal const string ExportHelp = "仅导出最近一场，先预览清单再确认";
        internal const string Reset = "恢复默认";
        internal const string Close = "关闭";
        internal const string Starting = "启动中";
        internal const string LaunchError = "启动失败";
        internal const string Connected = "已连接";
        internal const string Connecting = "连接中";
        internal const string Disconnected = "已断开";
        internal const string Fault = "有问题";
        internal const string NotReady = "游戏还没准备好";
        internal const string ActionError = "出招时出错";
        internal const string AutoOff = "自动出招已关，按 {key} 再打开";
        internal static string StopNext
        {
            get { return System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en"
                ? "Auto off for next fight" : "已停止，下一场不会自动出招"; }
        }
        internal static string StopAwaiting
        {
            get { return System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en"
                ? "Auto off. Confirming battle" : "自动出招保持关闭，等待确认战斗"; }
        }
        internal static string StopHeld
        {
            get { return System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en"
                ? "Auto off. {key} to resume" : "自动出招保持关闭，按 {key} 恢复"; }
        }
        internal const string PlayerStopped = "你已接手，自动出招已关";
        internal const string ConnectionLost = "连接断开";
        internal const string Settling = "上一手还没打完，稍后再按 {key}";
        internal const string Computing = "建议还没算完，稍后再按 {key}";
        internal const string Defeat = "战斗失败";
        internal const string Ended = "战斗已结束";
        internal const string Uncertain = "无法确认上一手由谁出招";
        internal const string ItemWaiting = "正在等道具生效，暂不出招";
        internal const string AfterConfirmation = "，确认后按 ";
        internal const string ItemMissing = "未确认道具效果";
        internal const string WaitingReceipt = "正在确认上一手，暂不出招";
        internal const string NoReceipt = "15 秒没看到结果";
        internal const string Slow = "这一手算得太久";
        internal const string Idle = "战斗 15 秒没动静";
        internal const string NotSent = "这一手没能打出去";
        internal const string Retreated = "已撤退";
        internal const string Victory = "战斗胜利";
        internal const string End = "战斗结束";
        internal const string Hero = "英雄";
        internal const string Damage = "伤害 ";
        internal const string Healing = "治疗 ";
        internal const string Used = "用掉道具";
        internal const string SaveError = "保存失败：";
        internal const string Permission = "没有写入权限";
        internal const string FileError = "设置文件写不进去";
        internal const string DeleteQuestion = "删除本次运行的全部战斗记录？删除后无法恢复";
        internal const string Offline = "记录服务未连接，请启动配套程序后重试";
        internal const string Busy = "正在处理，请稍候";
        internal const string RequestError = "操作失败，请检查连接和写入权限后重试";
        internal const string Empty = "还没有记录，请先完成一场战斗";
        internal const string Manifest = " 场 · battle.json（出招对照、预测、结果和缺失项，不含姓名和原始数据）";
        internal const string Exported = "已导出到本地 DD2Advisor 的 exports 文件夹";
        internal const string ExportedUserLogs = "已导出到本地顾问日志的 exports 文件夹";
        internal const string Deleted = "已删除本次运行的战斗记录";
        internal const string LowRisk = "阵亡风险很低";
        internal const string RiskPrefix = "阵亡风险：";
        internal const string GameKey = "这是游戏按键，请换一个";
        internal const string OccupiedPrefix = " 已用于“";
        internal const string OccupiedSuffix = "”，请换一个";
        internal const string UnsupportedKey = "请选择未占用的 F1–F4、F7、F8 或 F11";
    }

    internal static class PanelText
    {
        internal static string[] Compatibility(string reason, bool mod, bool textOnly, Decision pick)
        {
            if (textOnly)
            {
                string action = "请手动出招，确认模组后再试";
                if (pick != null && pick.Stage == "final")
                {
                    string why = Explanation(pick);
                    action = PanelPlan.Caption(pick);
                    if (!why.Contains("%") && !why.Contains("％")) action += " · " + why;
                }
                return new[] { "只给文字建议 · 请手动出招", reason.Replace("，仅显示文字建议", ""), action };
            }
            const string stopped = " · 建议和自动出招已停用";
            if (mod) return new[] { "模组改变了战斗规则" + stopped, reason, "请手动出招，停用该模组后重试" };
            if (reason.Contains("规则表")) return new[] { "规则表或 DLC 已变化" + stopped,
                "当前规则未经核对，请手动出招", "请更新到支持当前规则和 DLC 的顾问版本" };
            if (reason.Contains("游戏模块") || reason.Contains("游戏程序集"))
                return new[] { "游戏版本暂不支持" + stopped, reason, "请手动出招，等待顾问适配当前游戏版本" };
            if (reason.Contains("插件") || reason.Contains("组件") || reason.Contains("组合"))
                return new[] { "三件插件不配套" + stopped, reason, "退出游戏，移出旧版插件并重新解压顾问整包" };
            return new[] { "顾问检查失败" + stopped, reason, "请手动出招，重启游戏或重新解压整包" };
        }

        internal static string Reason(string code)
        {
            switch (code)
            {
                case null: return "";
                case "auto_starting": return "启动中…";
                case "auto_start_failed": return "顾问服务启动失败";
                case "connected": return "已就绪 · 等待战斗开始";
                case "connecting": return "连接中…";
                case "disconnected": return "连接断开";
                case "waiting_turn": return "等待我方回合";
                case "panel_closed": return UiStyle.PanelClosed("F8");
                case "native_version": return "版本不匹配";
                case "game_version": return "不支持当前游戏版本";
                case "probe_binding": return "读不到战斗";
                case "screen_gate": return "读不到游戏画面";
                case "transport_setup": return "连接失败";
                case "service_version": return "版本不匹配";
                case "policy": return "按当前局面选出";
                case "initial": return "计算中…";
                case "forced": return "这一手只能这样出";
                case "unclear": return "按当前局面选出";
                case "unsupported_action": return "这一招还不支持";
                case "unsupported_chapter": return "这一章还不支持";
                case "phase_lungs": return "肺部转相资料不全，留意蓄气";
                case "phase_eyes": return "眼柄转相资料不全，留意形态变化";
                case "phase_arms": return "手臂转相资料不全，留力应对下一阶段";
                case "phase_body": return "躯体转相资料不全，留力应对下一阶段";
                case "phase_cherub": return "天使转相资料不全，留意召唤";
                case "phase_phantom": return "幻影转相资料不全，留意决斗";
                case "frame_oversize": return "战斗资料过大";
                case "incomplete_state": return "状态资料不完整";
                case "unmapped": return "没找到能用的招式";
                case "no_evidenced_choice": return "没找到合适的招式";
                case "timeout": return "这一手算超时了";
                case "runtime_mismatch": return "模组文件有问题";
                case "worker_unavailable": return "计算中断";
                case "incompatible": return "不支持当前游戏版本";
                case "waiting": return "计算中…";
                case "changed": return "建议已更新";
                case "anchor_missing": return "建议已出，画面标记暂时画不了";
                default: return code != null && code.EndsWith("_version", System.StringComparison.Ordinal) ? "版本不匹配" : "这一手算不出来";
            }
        }

        internal static string Remedy(string code, string settingsKey)
        {
            switch (code)
            {
                case "auto_starting": return "请稍候，也可照常游戏";
                case "connecting": return "请稍候，久未连接可检查随游戏启动";
                case "waiting_turn": return "轮到我方时会显示建议";
                case "waiting": case "initial": return "请稍候，也可自行出招";
                case "auto_start_failed": return "请检查防护历史并重新解压顾问整包";
                case "disconnected": return "自动重连中，你可以照常出招";
                case "native_version": return "请重新安装模组";
                case "service_version": return "请重新安装模组";
                case "game_version": return "请等模组更新";
                case "incompatible": return "请等模组更新";
                case "probe_binding": return "请重开游戏，还不行就重装模组";
                case "screen_gate": return "请重开游戏，还不行就重装模组";
                case "transport_setup": return "请重开游戏";
                case "runtime_mismatch": return "请重新安装模组";
                default: return code != null && code.EndsWith("_version", System.StringComparison.Ordinal) ? "请重新安装模组" : "";
            }
        }

        internal static string Status(string connection, string failure, bool inBattle, bool playerTurn,
                                      string turnStatus)
        {
            if (failure != null) return failure;
            if (connection != "connected" || !inBattle) return connection;
            return playerTurn ? turnStatus ?? "waiting" : "waiting_turn";
        }

        internal static bool ShowRecommendationMarks(Decision row, bool panelEnabled)
        {
            return row != null && row.Stage == "final";
        }

        internal static bool KeepPanel(bool enabled, long closedHintUntil, long now)
        {
            return enabled || closedHintUntil > now;
        }

        internal static string ServiceConnection(string version, string status, double age, out bool workerRestarting)
        {
            string connection = Connection(version, status, age);
            workerRestarting = connection == "connecting" && status == "worker_restarting";
            return connection;
        }

        internal static string Connection(string version, string status, double age)
        {
            if (age < -0.25 || age > 1.5) return "disconnected";
            if (version != UiStyle.Version) return "service_version";
            return status == "connected" || status == "runtime_mismatch" ? status : "connecting";
        }

        internal static string Format(Decision decision, string status, bool details = false)
        {
            if (decision == null) return Reason(status);
            if (decision.Stage != "final") return Reason("waiting");
            string target = decision.TargetName ?? "目标";
            string skill = decision.SkillName ?? (decision.IsItem ? "道具" : "技能");
            string basis = Explanation(decision);
            if (basis.Length == 0) basis = Reason("unclear");
            string title = skill + (decision.Actor == decision.Target ? "" : " → " + target);
            if (decision.TargetKind == "move" && decision.ActorName != null)
                title = decision.ActorName.Split('（')[0] + title;
            if (decision.Action == "pass") title = (decision.ActorName ?? "当前英雄") + "：跳过这一手";
            string warning = ForecastWarning(decision);
            if (!decision.Win.HasValue) return title + " · " + warning + " · " + basis;
            title += " · 胜率 " + WinText(decision);
            if (Approximate(decision))
                return title + " · " + basis + (warning == null ? "" : " · " + warning) +
                    (details ? "\n" + SampleCount(decision) : "");
            if (decision.Hp.HasValue) title += " · 预计剩余血量 " + Percent(decision.Hp.Value);
            if (decision.Stress.HasValue) title += " · 预计压力 " + (decision.Stress.Value * 10).ToString("0.0");
            if (basis.Length != 0) title += " · " + basis;
            if (!details) return title;
            string figures = "";
            if (decision.CleanWin.HasValue) figures = "\n模拟无阵亡获胜 " + Percent(decision.CleanWin.Value);
            if (decision.AnyDeath.HasValue)
                figures += (figures.Length == 0 ? "\n" : " · ") + "阵亡风险 " + Percent(decision.AnyDeath.Value);
            if (decision.Samples > 0) figures += (figures.Length == 0 ? "\n" : " · ") + decision.Samples + " 次";
            if (decision.Win == 0 && decision.Rounds.HasValue)
                figures += "\n预计还要 " + decision.Rounds.Value.ToString("0.0",
                    System.Globalization.CultureInfo.InvariantCulture) + " 回合";
            string note = status == "changed" || status == "anchor_missing" ? " · " + Reason(status) : "";
            return title + figures + note;
        }

        internal static bool Approximate(Decision d)
        {
            return d.Samples <= 80 || d.PartialActions || d.PartialMemory || d.InventoryFallback;
        }

        internal static string WinText(Decision d)
        {
            if (d.Stage != "final" || !d.Win.HasValue) return "";
            if (!Approximate(d)) return Percent(d.Win.Value);
            double rounded = System.Math.Round(d.Win.Value * 20, System.MidpointRounding.AwayFromZero) * 5;
            return "约 " + rounded.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";
        }

        internal static string SampleCount(Decision d)
        {
            return UiText.Simulate + d.Samples + UiText.Times;
        }

        internal static string ForecastWarning(Decision d)
        {
            if (!d.Win.HasValue)
            {
                if (d.Reason == "forced") return "固定招式，不估胜率";
                return d.LockDecision ? "专用打法未估胜率" : "暂无胜率估算";
            }
            if (d.PartialActions) return "有些招式没算进去，胜率仅供参考";
            if (d.PartialMemory) return UiStyle.PartialMemory;
            if (d.InventoryFallback) return "没读到背包，治疗道具先留着";
            return null;
        }

        internal static string Explanation(Decision d)
        {
            string reason = d.Explanation ?? Reason(d.Reason);
            if (!d.Win.HasValue && reason.Contains("%")) return Reason("unclear");
            return reason;
        }

        private static string Percent(double ratio) { return PanelPlan.Percent(ratio); }
    }
}
