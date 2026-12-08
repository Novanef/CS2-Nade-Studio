"""Tests unitaires d'ImpactTracker (core/impact.py) — décide si la dernière
détonation remontée par le plugin doit devenir le point d'impact du draft en cours
(après la capture) ou d'un lineup de la bibliothèque sans impact (après un test)."""

from core.impact import ImpactTracker
from core.models import Position


def detonation(sequence, grenade_type="smoke", x=10.0, y=20.0, z=30.0) -> dict:
    return {"sequence": sequence, "grenadeType": grenade_type, "x": x, "y": y, "z": z}


def test_not_armed_ignores_detonations():
    tracker = ImpactTracker()

    assert tracker.on_detonation(detonation(5)) is None


def test_draft_records_detonation_newer_than_baseline():
    tracker = ImpactTracker()
    tracker.arm_for_draft("smoke", baseline_sequence=3)

    action = tracker.on_detonation(detonation(4, x=1, y=2, z=3))

    assert action is not None
    assert action.target == "draft"
    assert action.lineup_id is None
    assert action.position == Position(x=1, y=2, z=3)


def test_detonation_not_newer_than_baseline_is_ignored():
    tracker = ImpactTracker()
    tracker.arm_for_draft("smoke", baseline_sequence=3)

    assert tracker.on_detonation(detonation(3)) is None


def test_missing_detonation_is_ignored():
    tracker = ImpactTracker()
    tracker.arm_for_draft("smoke", baseline_sequence=0)

    assert tracker.on_detonation(None) is None


def test_wrong_grenade_type_is_ignored():
    tracker = ImpactTracker()
    tracker.arm_for_draft("smoke", baseline_sequence=0)

    assert tracker.on_detonation(detonation(1, grenade_type="flash")) is None


def test_same_detonation_polled_twice_is_applied_once():
    tracker = ImpactTracker()
    tracker.arm_for_draft("smoke", baseline_sequence=0)

    first = tracker.on_detonation(detonation(1))
    second = tracker.on_detonation(detonation(1))

    assert first is not None
    assert second is None


def test_draft_stays_armed_and_latest_detonation_wins():
    tracker = ImpactTracker()
    tracker.arm_for_draft("smoke", baseline_sequence=0)

    tracker.on_detonation(detonation(1, x=1))
    action = tracker.on_detonation(detonation(2, x=99))

    assert tracker.is_armed
    assert action.position.x == 99


def test_draft_grenade_type_can_change_after_arming():
    tracker = ImpactTracker()
    tracker.arm_for_draft("smoke", baseline_sequence=0)

    tracker.update_draft_grenade_type("molotov")

    assert tracker.on_detonation(detonation(1, grenade_type="smoke")) is None
    assert tracker.on_detonation(detonation(2, grenade_type="molotov")) is not None


def test_lineup_without_landing_is_armed_and_recorded_once():
    tracker = ImpactTracker()

    armed = tracker.arm_for_lineup("l1", "flash", has_landing=False, baseline_sequence=7)
    action = tracker.on_detonation(detonation(8, grenade_type="flash"))

    assert armed is True
    assert action.target == "lineup"
    assert action.lineup_id == "l1"
    assert tracker.is_armed is False
    assert tracker.on_detonation(detonation(9, grenade_type="flash")) is None


def test_lineup_with_existing_landing_is_never_armed():
    tracker = ImpactTracker()

    armed = tracker.arm_for_lineup("l1", "flash", has_landing=True, baseline_sequence=7)

    assert armed is False
    assert tracker.is_armed is False
    assert tracker.on_detonation(detonation(8, grenade_type="flash")) is None


def test_arming_for_lineup_does_not_override_draft_in_progress():
    # Pendant une création (draft armé), un test vers la bibliothèque ne doit pas voler
    # l'impact du draft — un test sur le draft teste justement ce draft.
    tracker = ImpactTracker()
    tracker.arm_for_draft("smoke", baseline_sequence=0)

    armed = tracker.arm_for_lineup("l1", "smoke", has_landing=False, baseline_sequence=0)

    assert armed is False
    assert tracker.on_detonation(detonation(1)).target == "draft"


def test_disarm_stops_recording():
    tracker = ImpactTracker()
    tracker.arm_for_draft("smoke", baseline_sequence=0)

    tracker.disarm()

    assert tracker.is_armed is False
    assert tracker.on_detonation(detonation(1)) is None
