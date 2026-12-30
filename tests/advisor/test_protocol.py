from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "advisor-service"))
from protocol import decode, encode


class ProtocolTest(unittest.TestCase):
    def test_shared_vectors(self):
        ok, *bad = (Path(__file__).parent / "fixtures/protocol.jsonl").read_bytes().splitlines()
        self.assertEqual(encode(decode(ok)), ok)
        for line in bad + [ok + b" " * 65536, ok[:-1] + b',"extra":NaN}']:
            with self.assertRaises(ValueError):
                decode(line)
