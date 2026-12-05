import hashlib
import json

from PIL import Image, ImageOps

SIZE = 100
KINDS = {".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp"}
MAX_BYTES = 20 * 1024 * 1024
MAX_PIXELS = 40_000_000


def make_avatars(folder):
    if folder is None:
        return {"skipped": "no folder"}
    source = folder / "own"
    made = folder / "made"
    if not source.is_dir():
        return {"skipped": "no pictures"}
    made.mkdir(parents=True, exist_ok=True)
    pictures, kept, failed = [], set(), 0
    for path in sorted(source.iterdir()):
        if not path.is_file() or path.suffix.lower() not in KINDS or path.stat().st_size > MAX_BYTES:
            continue
        name = hashlib.sha256(path.read_bytes()).hexdigest()[:12]
        target = made / f"{name}.webp"
        if not target.exists() and not shrink(path, target):
            failed += 1
            continue
        if name not in kept:
            pictures.append(name)
            kept.add(name)
    for old in made.glob("*.webp"):
        if old.stem not in kept:
            old.unlink()
    index = made / "index.json"
    pending = made / "index.json.tmp"
    pending.write_text(json.dumps({"pictures": pictures}), encoding="utf-8")
    pending.replace(index)
    return {"pictures": len(pictures), "failed": failed}


def shrink(path, target):
    pending = target.with_name(target.name + ".tmp")
    try:
        with Image.open(path) as image:
            if image.width * image.height > MAX_PIXELS:
                return False
            image.seek(0)
            upright = ImageOps.exif_transpose(image)
            grey = ImageOps.fit(upright.convert("L"), (SIZE, SIZE), Image.Resampling.LANCZOS, centering=(0.5, 0.4))
            grey.save(pending, "WEBP", quality=82, method=6)
        pending.replace(target)
        return True
    except (OSError, ValueError, Image.DecompressionBombError, SyntaxError):
        pending.unlink(missing_ok=True)
        return False
