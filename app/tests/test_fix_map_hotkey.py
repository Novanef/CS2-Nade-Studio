"""Tests d'intégration de F7 (main.on_fix_map_hotkey) : stockage réel dans tmp_path ;
seul le plugin est remplacé (change_map/get_map_name enregistrent l'appel au lieu de
changer la carte du serveur)."""

import json

import pytest

import main
from core import plugin_client, storage


def lineup_dict(id, mapId):
    return {
        "id": id,
        "mapId": mapId,
        "side": "T",
        "grenadeType": "smoke",
        "spotName": "Spot",
        "source": "manual",
        "createdAt": "2026-01-01T00:00:00+00:00",
        "updatedAt": "2026-01-01T00:00:00+00:00",
        "waypoints": [],
    }


class FakeServer:
    def __init__(self, map_name):
        self.map_name = map_name
        self.changed_to = []

    def get_map_name(self, *args, **kwargs):
        return self.map_name

    def change_map(self, map_id, *args, **kwargs):
        self.changed_to.append(map_id)


@pytest.fixture
def server(tmp_path, monkeypatch):
    lineups_file = tmp_path / "lineups.json"
    lineups_file.write_text(json.dumps([lineup_dict("a", "dust2")]), encoding="utf-8")
    monkeypatch.setattr(storage, "USER_DIR", tmp_path)
    monkeypatch.setattr(storage, "LINEUPS_FILE", lineups_file)

    fake = FakeServer("de_mirage")
    monkeypatch.setattr(plugin_client, "get_map_name", fake.get_map_name)
    monkeypatch.setattr(plugin_client, "change_map", fake.change_map)
    monkeypatch.setattr(main, "_pending_map_fix", None)
    monkeypatch.setattr(main, "_active_lineup_id", None)
    monkeypatch.setattr(main, "main_window", None)
    return fake


def test_f7_without_pending_mismatch_loads_map_of_selected_lineup(server):
    main._active_lineup_id = "a"

    main.on_fix_map_hotkey()

    assert server.changed_to == ["dust2"]


def test_f7_pending_mismatch_takes_priority(server):
    main._active_lineup_id = "a"
    main._pending_map_fix = "inferno"

    main.on_fix_map_hotkey()

    assert server.changed_to == ["inferno"]
    assert main._pending_map_fix is None


def test_f7_does_nothing_when_server_already_on_that_map(server):
    server.map_name = "de_dust2"
    main._active_lineup_id = "a"

    main.on_fix_map_hotkey()

    assert server.changed_to == []


def test_f7_without_any_target_does_nothing(server):
    main.on_fix_map_hotkey()

    assert server.changed_to == []
