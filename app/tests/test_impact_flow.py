"""Tests d'intégration du flux « point d'impact » côté app (main.py) : stockage réel
dans tmp_path, vraie CaptureSession et vrai ImpactTracker. Seul le plugin (serveur
CS2) est remplacé, par une fausse source de détonations — plugin_client a ses propres
tests d'intégration HTTP dans test_plugin_client.py."""

import json

import pytest

import main
from core import plugin_client, storage
from core.capture import CaptureSession
from core.impact import ImpactTracker
from core.models import Position, ViewAngle, Waypoint


def make_lineup_dict(**overrides) -> dict:
    defaults = dict(
        id="a",
        mapId="mirage",
        side="T",
        grenadeType="smoke",
        category="standard",
        spawnPoint=None,
        spotName="Window smoke",
        notes="",
        favorite=False,
        source="plugin_capture",
        createdAt="2026-01-01T00:00:00+00:00",
        updatedAt="2026-01-01T00:00:00+00:00",
        waypoints=[
            {
                "order": 1,
                "type": "throw",
                "referenceType": "both",
                "position": {"x": 1, "y": 2, "z": 3},
                "viewAngle": {"yaw": 0, "pitch": 0},
                "movement": "stand",
                "clickType": "left",
                "crouch": False,
                "screenshotRef": None,
                "screenshotZoomRef": None,
                "description": None,
                "captured": True,
            }
        ],
    )
    defaults.update(overrides)
    return defaults


class FakeDetonations:
    """Dernière détonation telle que la renverrait GET /grenades/last-detonation."""

    def __init__(self):
        self.last = None

    def detonate(self, sequence, grenade_type="smoke", x=0.0, y=0.0, z=0.0):
        self.last = {"sequence": sequence, "grenadeType": grenade_type, "x": x, "y": y, "z": z}

    def get(self, *args, **kwargs):
        return self.last


@pytest.fixture
def isolated_storage(tmp_path, monkeypatch):
    lineups_file = tmp_path / "lineups.json"
    lineups_file.write_text("[]", encoding="utf-8")
    monkeypatch.setattr(storage, "USER_DIR", tmp_path)
    monkeypatch.setattr(storage, "LINEUPS_FILE", lineups_file)
    return lineups_file


@pytest.fixture
def detonations(monkeypatch):
    fake = FakeDetonations()
    monkeypatch.setattr(plugin_client, "get_last_detonation", fake.get)
    return fake


@pytest.fixture
def api(isolated_storage, detonations, monkeypatch):
    monkeypatch.setattr(main, "capture_session", CaptureSession())
    monkeypatch.setattr(main, "impact_tracker", ImpactTracker())
    return main.Api()


def seed(lineups_file, lineups):
    lineups_file.write_text(json.dumps(lineups), encoding="utf-8")


def fake_capture():
    """Équivalent d'une capture réussie, sans screenshot ni plugin."""
    main.capture_session.draft.waypoint = Waypoint(
        order=1,
        type="throw",
        referenceType="both",
        position=Position(x=1, y=2, z=3),
        viewAngle=ViewAngle(yaw=0, pitch=0),
        movement="stand",
        clickType="left",
        crouch=False,
        captured=True,
    )
    main._arm_impact_for_draft()


def test_grenade_thrown_after_f9_becomes_landing_of_saved_lineup(api, isolated_storage, detonations):
    detonations.detonate(1, x=-999)  # lancer antérieur à la capture : ignoré
    api.start_capture(mapId="mirage", side="T", grenadeType="smoke", spotName="Window smoke")
    fake_capture()

    detonations.detonate(2, x=100, y=200, z=10)
    main._poll_impact_once()
    result = api.save_capture()

    assert result["status"] == "saved"
    saved = storage.load_lineups()[0]
    assert saved.landingPosition == Position(x=100, y=200, z=10)


def test_latest_throw_before_saving_wins(api, isolated_storage, detonations):
    api.start_capture(mapId="mirage", side="T", grenadeType="smoke", spotName="Window smoke")
    fake_capture()

    detonations.detonate(1, x=1)
    main._poll_impact_once()
    detonations.detonate(2, x=2)
    main._poll_impact_once()
    api.save_capture()

    assert storage.load_lineups()[0].landingPosition.x == 2


def test_save_or_cancel_disarms_tracking(api, isolated_storage, detonations):
    api.start_capture(mapId="mirage", side="T", grenadeType="smoke", spotName="Window smoke")
    fake_capture()

    api.cancel_capture()

    assert main.impact_tracker.is_armed is False


def test_f6_on_library_lineup_without_landing_records_it(api, isolated_storage, detonations):
    seed(isolated_storage, [make_lineup_dict(id="a")])
    detonations.detonate(5)

    main._arm_impact_for_lineup("a")
    detonations.detonate(6, x=42, y=43, z=44)
    main._poll_impact_once()

    assert storage.get_lineup("a").landingPosition == Position(x=42, y=43, z=44)


def test_f6_on_library_lineup_with_landing_never_overwrites_it(api, isolated_storage, detonations):
    seed(isolated_storage, [make_lineup_dict(id="a", landingPosition={"x": 1, "y": 1, "z": 1})])

    main._arm_impact_for_lineup("a")
    detonations.detonate(1, x=500)
    main._poll_impact_once()

    assert storage.get_lineup("a").landingPosition == Position(x=1, y=1, z=1)


def test_edit_without_new_throw_keeps_existing_landing(api, isolated_storage, detonations):
    seed(isolated_storage, [make_lineup_dict(id="a", landingPosition={"x": 9, "y": 9, "z": 9})])

    api.start_edit_capture("a")
    api.save_capture()

    assert storage.get_lineup("a").landingPosition == Position(x=9, y=9, z=9)


def test_plugin_unreachable_while_polling_is_harmless(api, isolated_storage, monkeypatch):
    api.start_capture(mapId="mirage", side="T", grenadeType="smoke", spotName="Window smoke")
    fake_capture()

    def unreachable(*args, **kwargs):
        raise plugin_client.PluginUnavailableError("down")

    monkeypatch.setattr(plugin_client, "get_last_detonation", unreachable)

    assert main._poll_impact_once() is None
    assert main.impact_tracker.is_armed is True
