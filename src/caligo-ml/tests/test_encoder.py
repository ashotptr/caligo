import numpy as np
import pytest
from fastapi.testclient import TestClient
from tiny_onnx import encoder_model, encoder_tokenizer

from caligo_ml.deep.encoder import TextEncoder
from caligo_ml.service.app import app


@pytest.fixture
def folder(tmp_path):
    (tmp_path / "model.onnx").write_bytes(encoder_model())
    (tmp_path / "tokenizer.json").write_text(encoder_tokenizer(), encoding="utf-8")
    return tmp_path


def test_a_text_becomes_the_unit_length_mean_of_its_words(folder):
    vectors = TextEncoder(folder).embed(["bad good"])

    assert vectors.shape == (1, 3)
    assert np.allclose(vectors[0], [1 / np.sqrt(2), 1 / np.sqrt(2), 0])


def test_padding_in_a_batch_never_changes_a_vector(folder):
    encoder = TextEncoder(folder, batch_size=8)
    alone = encoder.embed(["good song"])
    together = encoder.embed(["good song", "bad bad bad good song song"])

    assert np.allclose(alone[0], together[0])
    assert np.allclose(np.linalg.norm(together, axis=1), 1)


def test_repeating_words_keeps_the_meaning(folder):
    once, twice = TextEncoder(folder).embed(["good song", "good good song song"])

    assert np.allclose(once, twice)


def test_the_service_embeds_texts_and_says_when_no_encoder_is_installed(folder, tmp_path_factory, monkeypatch):
    monkeypatch.setenv("ML_ROOT", str(tmp_path_factory.mktemp("ml")))
    monkeypatch.setenv("ML_DATABASE_URL", f"sqlite:///{(tmp_path_factory.mktemp('db') / 'caligoml.db').as_posix()}")
    monkeypatch.setenv("ML_SCHEDULE", "off")
    monkeypatch.delenv("ML_CATALOG_DATABASE_URL", raising=False)
    monkeypatch.setenv("ML_ENCODER_DIR", str(folder))

    with TestClient(app) as client:
        reply = client.post("/embed/text", json={"texts": ["good song", "bad"]})
        body = reply.json()

        assert reply.status_code == 200
        assert body["dimensions"] == 3
        assert len(body["vectors"]) == 2
        assert client.post("/embed/text", json={"texts": []}).status_code == 422

    monkeypatch.setenv("ML_ENCODER_DIR", str(tmp_path_factory.mktemp("empty")))

    with TestClient(app) as client:
        assert client.post("/embed/text", json={"texts": ["good"]}).status_code == 503
