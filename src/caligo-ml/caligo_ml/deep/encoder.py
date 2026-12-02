import threading
from pathlib import Path

import numpy as np

NAME = "all-MiniLM-L6-v2"


class TextEncoder:
    def __init__(self, folder, max_length=256, batch_size=32, threads=1):
        self.folder = Path(folder)
        self.max_length = max_length
        self.batch_size = batch_size
        self.threads = threads
        self.name = NAME
        self._session = None
        self._tokenizer = None
        self._lock = threading.Lock()

    @property
    def installed(self):
        return (self.folder / "model.onnx").is_file() and (self.folder / "tokenizer.json").is_file()

    def session(self):
        with self._lock:
            if self._session is None:
                import onnxruntime

                options = onnxruntime.SessionOptions()
                options.intra_op_num_threads = self.threads
                self._session = onnxruntime.InferenceSession(
                    str(self.folder / "model.onnx"), options, providers=["CPUExecutionProvider"])
            return self._session

    def tokens(self):
        with self._lock:
            if self._tokenizer is None:
                from tokenizers import Tokenizer

                tokenizer = Tokenizer.from_file(str(self.folder / "tokenizer.json"))
                tokenizer.enable_truncation(self.max_length)
                tokenizer.enable_padding()
                self._tokenizer = tokenizer
            return self._tokenizer

    def embed(self, texts):
        session = self.session()
        wanted = {item.name for item in session.get_inputs()}
        vectors = []
        for start in range(0, len(texts), self.batch_size):
            encoded = self.tokens().encode_batch([str(text) for text in texts[start:start + self.batch_size]])
            mask = np.array([item.attention_mask for item in encoded], dtype=np.int64)
            feeds = {
                "input_ids": np.array([item.ids for item in encoded], dtype=np.int64),
                "attention_mask": mask,
                "token_type_ids": np.array([item.type_ids for item in encoded], dtype=np.int64),
            }
            hidden = session.run(None, {name: value for name, value in feeds.items() if name in wanted})[0]
            weights = mask[:, :, None].astype(np.float32)
            pooled = (hidden * weights).sum(axis=1) / np.clip(weights.sum(axis=1), 1e-9, None)
            vectors.append(pooled / np.clip(np.linalg.norm(pooled, axis=1, keepdims=True), 1e-12, None))
        return np.vstack(vectors).astype(np.float32)
