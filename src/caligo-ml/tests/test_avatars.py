import json

from PIL import Image

from caligo_ml.service import avatars


def picture(path, size, colour, kind):
    Image.new("RGB", size, colour).save(path, kind)


def test_pictures_become_small_grey_squares(tmp_path):
    own = tmp_path / "own"
    own.mkdir()
    picture(own / "wide.png", (300, 200), (200, 30, 30), "PNG")
    picture(own / "tall.jpg", (120, 400), (10, 90, 200), "JPEG")
    (own / "notes.txt").write_text("not a picture", encoding="utf-8")
    (own / "broken.png").write_bytes(b"\x89PNG not really")

    result = avatars.make_avatars(tmp_path)

    made = sorted((tmp_path / "made").glob("*.webp"))
    index = json.loads((tmp_path / "made" / "index.json").read_text(encoding="utf-8"))
    assert result == {"pictures": 2, "failed": 1}
    assert len(made) == 2
    assert sorted(index["pictures"]) == sorted(path.stem for path in made)
    for path in made:
        with Image.open(path) as image:
            assert image.size == (avatars.SIZE, avatars.SIZE)
            pixels = image.convert("RGB").getdata()
            assert max(max(abs(red - green), abs(green - blue)) for red, green, blue in pixels) <= 3
    assert not list((tmp_path / "made").glob("*.tmp"))


def test_a_removed_picture_disappears_and_runs_repeat_cleanly(tmp_path):
    own = tmp_path / "own"
    own.mkdir()
    picture(own / "a.png", (64, 64), (0, 0, 0), "PNG")
    picture(own / "b.png", (64, 64), (255, 255, 255), "PNG")
    avatars.make_avatars(tmp_path)
    (own / "a.png").unlink()

    result = avatars.make_avatars(tmp_path)

    index = json.loads((tmp_path / "made" / "index.json").read_text(encoding="utf-8"))
    assert result == {"pictures": 1, "failed": 0}
    assert [path.stem for path in (tmp_path / "made").glob("*.webp")] == index["pictures"]


def test_nothing_happens_without_a_folder(tmp_path):
    assert avatars.make_avatars(None) == {"skipped": "no folder"}
    assert avatars.make_avatars(tmp_path) == {"skipped": "no pictures"}
    assert not (tmp_path / "made").exists()
