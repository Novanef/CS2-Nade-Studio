"""Tests unitaires de core/spawns.py : parcours des spawns et des lineups instant depuis
le menu radio en jeu (page Spawns)."""

from core.models import Lineup, Position, SpawnPoint
from core.spawns import SpawnCycler, lineups_at_spawn


def _spawn(index: int, side="T") -> SpawnPoint:
    return SpawnPoint(id=f"{side}{index}", mapId="mirage", side=side, index=index, position=Position(index, 0, 0))


def _lineup(id: str, spawn: str | None, spotName="Smoke") -> Lineup:
    return Lineup(
        id=id, mapId="mirage", side="T", grenadeType="smoke", spotName=spotName,
        source="manual", createdAt="", updatedAt="", category="instant", spawnPoint=spawn,
    )


T = [_spawn(2), _spawn(1), _spawn(3)]  # volontairement dans le désordre
CT = [_spawn(1, "CT"), _spawn(2, "CT")]


def test_first_next_goes_to_lowest_index_of_side():
    cycler = SpawnCycler()

    spawn = cycler.next_spawn("T", T)

    assert spawn.id == "T1"
    assert cycler.position(T) == (1, 3)


def test_next_cycles_within_side():
    cycler = SpawnCycler()

    ids = [cycler.next_spawn("T", T).id for _ in range(4)]

    assert ids == ["T1", "T2", "T3", "T1"]


def test_switching_side_starts_at_first_spawn_of_that_side():
    cycler = SpawnCycler()
    cycler.next_spawn("T", T)
    cycler.next_spawn("T", T)

    spawn = cycler.next_spawn("CT", CT)

    assert spawn.id == "CT1"
    assert cycler.side == "CT"


def test_previous_goes_back_in_current_side_and_cycles():
    cycler = SpawnCycler()
    cycler.next_spawn("T", T)

    assert cycler.previous_spawn(T).id == "T3"
    assert cycler.previous_spawn(T).id == "T2"


def test_previous_without_current_spawn_returns_none():
    assert SpawnCycler().previous_spawn(T) is None


def test_no_spawn_for_side_returns_none():
    assert SpawnCycler().next_spawn("T", []) is None


def test_lineups_at_spawn_filters_and_sorts_by_name():
    lineups = [_lineup("a", "T1", "Zeta"), _lineup("b", "T2"), _lineup("c", "T1", "Alpha"), _lineup("d", None)]

    assert [l.id for l in lineups_at_spawn("T1", lineups)] == ["c", "a"]


def test_current_lineup_and_next_lineup_cycle():
    cycler = SpawnCycler()
    cycler.next_spawn("T", T)
    at_spawn = [_lineup("c", "T1", "Alpha"), _lineup("a", "T1", "Zeta")]

    assert cycler.current_lineup(at_spawn) == (at_spawn[0], 1, 2)
    assert cycler.next_lineup(at_spawn) == (at_spawn[1], 2, 2)
    assert cycler.next_lineup(at_spawn) == (at_spawn[0], 1, 2)


def test_moving_to_another_spawn_resets_lineup_choice():
    cycler = SpawnCycler()
    cycler.next_spawn("T", T)
    at_spawn = [_lineup("c", "T1", "Alpha"), _lineup("a", "T1", "Zeta")]
    cycler.next_lineup(at_spawn)

    cycler.next_spawn("T", T)

    assert cycler.current_lineup([_lineup("x", "T2")])[1] == 1


def test_no_lineup_at_spawn():
    cycler = SpawnCycler()
    cycler.next_spawn("T", T)

    assert cycler.current_lineup([]) is None
    assert cycler.next_lineup([]) is None


def test_reset_forgets_current_spawn():
    cycler = SpawnCycler()
    cycler.next_spawn("T", T)

    cycler.reset()

    assert cycler.previous_spawn(T) is None
    assert cycler.next_spawn("T", T).id == "T1"
