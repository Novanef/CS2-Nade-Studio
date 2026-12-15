"""Tests d'intégration de la page Spawns du menu radio (main.menu_spawn) : vrais spawns
de l'app (seed), lineups dans tmp_path ; seul le plugin est remplacé."""

import json

import pytest

import main
from core import plugin_client, storage


class FakePlugin:
    def __init__(self, map_name="de_mirage", bots=False):
        self.map_name = map_name
        self.bots = bots
        self.commands = []
        self.teleports = []
        self.equipped = []

    def get_map_name(self, *args, **kwargs):
        return self.map_name

    def get_player_positions(self, *args, **kwargs):
        return [{"isBot": True}] if self.bots else [{"isBot": False}]

    def run_command(self, cmd, *args, **kwargs):
        self.commands.append(cmd)

    def teleport_to_spawn(self, x, y, z, *args, **kwargs):
        self.teleports.append((x, y, z))
        return {"success": True, "spawnAngle": True}

    def equip_grenade(self, grenade, side, *args, **kwargs):
        self.equipped.append((grenade, side))
        return True


def mirage_t_spawns():
    return sorted(storage.list_spawnpoints("mirage", "T"), key=lambda s: s.index)


def instant_lineup(id, spawn_id, spotName):
    return {
        "id": id, "mapId": "mirage", "side": "T", "grenadeType": "smoke", "spotName": spotName,
        "source": "manual", "createdAt": "2026-01-01T00:00:00+00:00", "updatedAt": "2026-01-01T00:00:00+00:00",
        "waypoints": [], "category": "instant", "spawnPoint": spawn_id,
    }


@pytest.fixture
def setup(tmp_path, monkeypatch):
    first = mirage_t_spawns()[0]
    lineups_file = tmp_path / "lineups.json"
    lineups_file.write_text(json.dumps([
        instant_lineup("z", first.id, "Zeta"),
        instant_lineup("a", first.id, "Alpha"),
    ]), encoding="utf-8")
    monkeypatch.setattr(storage, "USER_DIR", tmp_path)
    monkeypatch.setattr(storage, "LINEUPS_FILE", lineups_file)

    fake = FakePlugin()
    for name in ("get_map_name", "get_player_positions", "run_command", "teleport_to_spawn", "equip_grenade"):
        monkeypatch.setattr(plugin_client, name, getattr(fake, name))
    statuses = []
    monkeypatch.setattr(main, "set_status", lambda state, message="": statuses.append((state, message)))
    monkeypatch.setattr(main, "_active_lineup_id", None)
    monkeypatch.setattr(main, "main_window", None)
    monkeypatch.setattr(main, "_spawn_cycler", main.SpawnCycler())
    monkeypatch.setattr(main, "_spawn_lineup_rank", None)
    return fake, statuses


def test_next_t_teleports_to_first_t_spawn_and_selects_its_lineup(setup):
    fake, statuses = setup
    first = mirage_t_spawns()[0]

    main.menu_spawn("spawn-t-next")

    assert fake.teleports == [(first.position.x, first.position.y, first.position.z)]
    assert main._active_lineup_id == "a"  # ordre alphabétique : Alpha avant Zeta
    assert main._spawn_lineup_rank == (1, 2)
    assert statuses[-1] == ("captured", f"Spawn T 1 / {len(mirage_t_spawns())}")


def test_spawn_without_lineup_says_so_and_clears_selection(setup):
    fake, statuses = setup
    main._active_lineup_id = "a"
    main.menu_spawn("spawn-t-next")

    main.menu_spawn("spawn-t-next")

    assert main._active_lineup_id is None
    assert main._spawn_lineup_rank is None
    assert statuses[-1] == ("captured", f"Spawn T 2 / {len(mirage_t_spawns())} · aucun lineup")


def test_next_lineup_cycles_without_teleporting(setup):
    fake, statuses = setup
    main.menu_spawn("spawn-t-next")

    main.menu_spawn("spawn-lineup-next")

    assert main._active_lineup_id == "z"
    assert main._spawn_lineup_rank == (2, 2)
    assert len(fake.teleports) == 1


def test_previous_goes_back_in_current_side(setup):
    fake, statuses = setup
    spawns = mirage_t_spawns()
    main.menu_spawn("spawn-t-next")

    main.menu_spawn("spawn-previous")

    last = spawns[-1]
    assert fake.teleports[-1] == (last.position.x, last.position.y, last.position.z)


def test_bots_are_kicked_before_teleporting(setup):
    fake, statuses = setup
    fake.bots = True

    main.menu_spawn("spawn-ct-next")

    assert fake.commands == ["bot_kick"]


def test_map_without_known_spawns_reports_error(setup):
    fake, statuses = setup
    fake.map_name = "de_inconnue"

    main.menu_spawn("spawn-t-next")

    assert fake.teleports == []
    assert statuses[-1][0] == "error"


def test_server_map_change_restarts_spawn_cycle(setup):
    fake, statuses = setup
    main.menu_spawn("spawn-t-next")
    main.menu_spawn("spawn-t-next")

    main._on_server_map_changed("de_mirage")
    main.menu_spawn("spawn-t-next")

    first = mirage_t_spawns()[0]
    assert fake.teleports[-1] == (first.position.x, first.position.y, first.position.z)


def test_spawn_with_lineup_puts_its_grenade_in_hand(setup):
    fake, _ = setup

    main.menu_spawn("spawn-t-next")

    assert fake.equipped == [("smoke", "T")]


def test_next_spawn_lineup_puts_its_grenade_in_hand(setup, tmp_path):
    fake, _ = setup
    first = mirage_t_spawns()[0]
    molotov = instant_lineup("m", first.id, "Molo")
    molotov["grenadeType"] = "molotov"
    lineups = json.loads((tmp_path / "lineups.json").read_text(encoding="utf-8")) + [molotov]
    (tmp_path / "lineups.json").write_text(json.dumps(lineups), encoding="utf-8")
    main.menu_spawn("spawn-t-next")  # Alpha (smoke)

    main.menu_spawn("spawn-lineup-next")  # Molo

    assert fake.equipped == [("smoke", "T"), ("molotov", "T")]


def test_spawn_without_lineup_does_not_equip(setup):
    fake, _ = setup
    main.menu_spawn("spawn-t-next")

    main.menu_spawn("spawn-t-next")  # 2e spawn T : aucun lineup

    assert fake.equipped == [("smoke", "T")]
