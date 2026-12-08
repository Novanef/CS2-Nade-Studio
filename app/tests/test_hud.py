"""Tests unitaires de core/hud.py : ce que le HUD en jeu affiche de l'état de l'app
(ligne d'état, carte du lineup) et l'exécution des actions du menu radio."""

from core import hud
from core.capture import CaptureDraft
from core.models import Lineup, Position, ViewAngle, Waypoint


def _waypoint(order: int) -> Waypoint:
    return Waypoint(
        order=order,
        type="throw",
        referenceType="aim",
        position=Position(0, 0, 0),
        viewAngle=ViewAngle(yaw=0, pitch=0),
        movement="stand",
        captured=True,
        crouch=False,
    )


def test_status_text_uses_message_when_given():
    assert hud.status_text("captured", "Téléporté au lineup") == "Téléporté au lineup"


def test_status_text_defaults_per_state_and_names_menu_key():
    assert hud.status_text("ready", "") == "Prêt à capturer (touche 5)"
    assert hud.status_text("idle", "") == "Aucune capture en cours"


def test_status_text_unknown_state_falls_back_to_state():
    assert hud.status_text("weird", "") == "weird"


def test_draft_summary_before_capture():
    draft = CaptureDraft(mapId="mirage", side="T", grenadeType="smoke", spotName="Smoke CT", movement="jump")

    assert hud.draft_summary(draft) == ("Smoke CT", "Smoke · à capturer")


def test_draft_summary_after_capture_and_unnamed():
    draft = CaptureDraft(mapId="mirage", side="T", grenadeType="molotov", spotName="", waypoint=_waypoint(1))

    assert hud.draft_summary(draft) == ("Nouveau lineup", "Molotov · position capturée")


def test_lineup_summary_counts_waypoints():
    lineup = Lineup(
        id="l1", mapId="inferno", side="T", grenadeType="he", spotName="HE banane",
        source="manual", createdAt="", updatedAt="", waypoints=[_waypoint(1), _waypoint(2)],
    )

    assert hud.lineup_summary(lineup) == ("HE banane", "HE · 2 waypoints")


def test_lineup_summary_singular_waypoint():
    lineup = Lineup(
        id="l1", mapId="inferno", side="T", grenadeType="flash", spotName="Flash",
        source="manual", createdAt="", updatedAt="", waypoints=[_waypoint(1)],
    )

    assert hud.lineup_summary(lineup)[1] == "Flash · 1 waypoint"


class _FakeMenu:
    """Réponses successives de GET /menu/actions."""

    def __init__(self, *responses):
        self.responses = list(responses)
        self.afters = []

    def __call__(self, after):
        self.afters.append(after)
        return self.responses.pop(0)


def test_poller_first_poll_ignores_backlog():
    calls = []
    fetch = _FakeMenu((7, [{"seq": 7, "action": "capture"}]))
    poller = hud.MenuActionPoller(fetch, {"capture": lambda: calls.append("capture")})

    poller.poll_once()

    assert calls == []
    assert fetch.afters == [0]


def test_poller_runs_each_new_action_once_in_order():
    calls = []
    fetch = _FakeMenu(
        (3, []),
        (5, [{"seq": 4, "action": "next"}, {"seq": 5, "action": "capture"}]),
        (5, []),
    )
    poller = hud.MenuActionPoller(fetch, {
        "next": lambda: calls.append("next"),
        "capture": lambda: calls.append("capture"),
    })

    poller.poll_once()
    poller.poll_once()
    poller.poll_once()

    assert calls == ["next", "capture"]
    assert fetch.afters == [0, 3, 5]


def test_poller_unknown_action_is_skipped():
    calls = []
    fetch = _FakeMenu((0, []), (1, [{"seq": 1, "action": "inconnue"}]))
    poller = hud.MenuActionPoller(fetch, {"capture": lambda: calls.append("capture")})

    poller.poll_once()
    poller.poll_once()

    assert calls == []


def test_poller_plugin_restart_resets_numbering():
    """Serveur redémarré : la numérotation du plugin repart de zéro."""
    calls = []
    fetch = _FakeMenu(
        (12, []),
        (0, []),
        (1, [{"seq": 1, "action": "capture"}]),
    )
    poller = hud.MenuActionPoller(fetch, {"capture": lambda: calls.append("capture")})

    poller.poll_once()
    poller.poll_once()
    poller.poll_once()

    assert calls == ["capture"]
    assert fetch.afters == [0, 12, 0]
