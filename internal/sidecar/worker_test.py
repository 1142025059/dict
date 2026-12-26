import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
import worker  # noqa: E402


class FakeTranslator:
    def translate_batch(self, batch, beam_size=4):
        out = []
        for tokens in batch:
            out.append(type("R", (), {"hypotheses": [["▁测", "试", "。</s>", "<pad>"]]})())
        return out


class FakeSP:
    def encode(self, text, out_type=str):
        return ["▁" + text]


class WorkerTests(unittest.TestCase):
    def test_clean_chinese(self):
        self.assertEqual(worker.clean_chinese("下午好, 我回复你的信 。"), "下午好，我回复你的信。")

    def test_model_spec_missing(self):
        spec = worker.ModelSpec("en-zh", "Z:/definitely-missing-model-dir", ">>cmn_Hans<<")
        self.assertFalse(spec.installed)

    def test_token_truncation_keeps_target_token_and_eos(self):
        w = worker.ModelWorker.__new__(worker.ModelWorker)
        w.spec = worker.ModelSpec("en-zh", ".", ">>cmn_Hans<<", max_source_tokens=5)
        w.src = FakeSP()
        # Replace FakeSP with a long sequence encoder.
        w.src.encode = lambda text, out_type=str: ["t"] * 20
        tokens = w._encode("hello")
        self.assertEqual(len(tokens), 5)
        self.assertEqual(tokens[0], ">>cmn_Hans<<")
        self.assertEqual(tokens[-1], "</s>")


if __name__ == "__main__":
    unittest.main()
