import hashlib
import sys
import urllib.request
from pathlib import Path

BASE = "https://huggingface.co/sentence-transformers/all-MiniLM-L6-v2/resolve/main/"
FILES = {
    "model.onnx": ("onnx/model_quint8_avx2.onnx", "b941bf19f1f1283680f449fa6a7336bb5600bdcd5f84d10ddc5cd72218a0fd21"),
    "tokenizer.json": ("tokenizer.json", "be50c3628f2bf5bb5e3a7f17b1f74611b2561a3a27eeab05e5aa30f411572037"),
}


def main(argv=None):
    folder = Path((argv if argv is not None else sys.argv[1:])[0])
    folder.mkdir(parents=True, exist_ok=True)
    for name, (remote, expected) in FILES.items():
        with urllib.request.urlopen(BASE + remote, timeout=120) as response:
            data = response.read()
        digest = hashlib.sha256(data).hexdigest()
        if digest != expected:
            raise SystemExit(f"{remote}: expected sha256 {expected}, got {digest}")
        (folder / name).write_bytes(data)


if __name__ == "__main__":
    main()
