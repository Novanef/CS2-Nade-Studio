"""Client HTTP vers le plugin CounterStrikeSharp (voir docs/structure-plugin-cs2sharp.md).

Ne parle jamais qu'à localhost : le plugin n'existe que sur le serveur dédié local
administré par l'utilisateur (voir la contrainte de sécurité dans CLAUDE.md).
"""

from __future__ import annotations

import requests

DEFAULT_PORT = 5050
DEFAULT_TIMEOUT = 2.0


class PluginUnavailableError(Exception):
    pass


def get_position(port: int = DEFAULT_PORT, timeout: float = DEFAULT_TIMEOUT) -> dict | None:
    """Renvoie {'x','y','z','pitch','yaw'} ou None si aucun joueur n'est trouvé côté serveur."""
    try:
        response = requests.get(f"http://localhost:{port}/position", timeout=timeout)
        response.raise_for_status()
    except requests.RequestException as exc:
        raise PluginUnavailableError(str(exc)) from exc

    data = response.json()
    if not data.get("Found"):
        return None

    return {
        "x": data["X"],
        "y": data["Y"],
        "z": data["Z"],
        "pitch": data["Pitch"],
        "yaw": data["Yaw"],
    }


def is_player_connected(port: int = DEFAULT_PORT, timeout: float = DEFAULT_TIMEOUT) -> bool:
    """True seulement si le plugin répond ET qu'un joueur est trouvé — regroupe
    "serveur non lancé" et "serveur lancé sans joueur" en un seul booléen, pour
    le badge de carte serveur de la fenêtre principale (voir main.py)."""
    try:
        return get_position(port=port, timeout=timeout) is not None
    except PluginUnavailableError:
        return False


def get_map_name(port: int = DEFAULT_PORT, timeout: float = DEFAULT_TIMEOUT) -> str | None:
    try:
        response = requests.get(f"http://localhost:{port}/status", timeout=timeout)
        response.raise_for_status()
    except requests.RequestException as exc:
        raise PluginUnavailableError(str(exc)) from exc

    return response.json().get("mapName")


def run_command(cmd: str, port: int = DEFAULT_PORT, timeout: float = DEFAULT_TIMEOUT) -> None:
    """Exécute une commande console arbitraire côté serveur (voir /debug/cmd,
    HttpApiServer.cs) — utilisé pour bot_kick avant une téléportation vers un
    spawn, un bot présent sur le spawn ferait atterrir le joueur sur lui."""
    try:
        response = requests.post(f"http://localhost:{port}/debug/cmd", params={"cmd": cmd}, data=b"", timeout=timeout)
        response.raise_for_status()
    except requests.RequestException as exc:
        raise PluginUnavailableError(str(exc)) from exc


def change_map(map_id: str, port: int = DEFAULT_PORT, timeout: float = DEFAULT_TIMEOUT) -> None:
    """Recharge le serveur sur une autre carte (voir run_command) — utilisé par le
    bouton "Changer de map" du picker de spawn quand la map serveur ne correspond
    pas à celle du lineup visé."""
    run_command(f"changelevel de_{map_id}", port=port, timeout=timeout)


def get_player_positions(port: int = DEFAULT_PORT, timeout: float = DEFAULT_TIMEOUT) -> list[dict]:
    """Positions de tous les joueurs valides, bots inclus (contrairement à
    get_position, qui ne prend que le premier humain) — voir HttpApiServer.cs,
    utilisé pour éviter de téléporter un joueur sur un bot qui occupe un spawn."""
    try:
        response = requests.get(f"http://localhost:{port}/debug/player_positions", timeout=timeout)
        response.raise_for_status()
    except requests.RequestException as exc:
        raise PluginUnavailableError(str(exc)) from exc

    return response.json().get("positions", [])


def get_last_detonation(port: int = DEFAULT_PORT, timeout: float = DEFAULT_TIMEOUT) -> dict | None:
    """Dernière détonation de grenade du joueur humain (voir GrenadeTracker côté
    plugin) : {'sequence','grenadeType','x','y','z'}, ou None si aucune grenade n'a
    encore explosé depuis le chargement du plugin. `sequence` augmente à chaque
    détonation — c'est lui qui permet de distinguer un nouveau lancer d'un ancien
    (voir core/impact.py)."""
    try:
        response = requests.get(f"http://localhost:{port}/grenades/last-detonation", timeout=timeout)
        response.raise_for_status()
    except requests.RequestException as exc:
        raise PluginUnavailableError(str(exc)) from exc

    data = response.json()
    if not data.get("Found"):
        return None

    return {
        "sequence": data["Sequence"],
        "grenadeType": data["GrenadeType"],
        "x": data["X"],
        "y": data["Y"],
        "z": data["Z"],
    }


def teleport(
    x: float,
    y: float,
    z: float,
    pitch: float,
    yaw: float,
    port: int = DEFAULT_PORT,
    timeout: float = DEFAULT_TIMEOUT,
) -> bool:
    payload = {"X": x, "Y": y, "Z": z, "Pitch": pitch, "Yaw": yaw}
    try:
        response = requests.post(f"http://localhost:{port}/teleport", json=payload, timeout=timeout)
        response.raise_for_status()
    except requests.RequestException as exc:
        raise PluginUnavailableError(str(exc)) from exc

    return bool(response.json().get("success"))


def equip_grenade(grenade: str, side: str, port: int = DEFAULT_PORT, timeout: float = 3.0) -> bool:
    """Met en main la grenade d'un lineup (type des lineups : smoke, flash, molotov, he,
    decoy ; un molotov devient une incendiaire pour un lineup CT, quel que soit le camp
    du joueur) et la donne au joueur s'il ne l'a pas. False si aucun joueur ou si elle n'a pas pu être prise en main. Le plugin fait
    défiler les grenades (`slot4`) jusqu'à la bonne : jusqu'à ~1,5 s, d'où le délai."""
    try:
        response = requests.post(f"http://localhost:{port}/equip", json={"Grenade": grenade, "Side": side}, timeout=timeout)
        response.raise_for_status()
    except requests.RequestException as exc:
        raise PluginUnavailableError(str(exc)) from exc

    return bool(response.json().get("success"))


def prepare_capture(port: int = DEFAULT_PORT, timeout: float = DEFAULT_TIMEOUT) -> dict | None:
    """Masque le HUD + trajectoire/caméra de grenade (voir HttpApiServer.cs) avant un
    screenshot. Renvoie l'état d'origine (dict opaque) à repasser tel quel à
    restore_capture(), ou None si aucun joueur trouvé (dans ce cas, ne pas appeler
    restore_capture)."""
    try:
        response = requests.post(f"http://localhost:{port}/capture/prepare", data=b"", timeout=timeout)
        response.raise_for_status()
    except requests.RequestException as exc:
        raise PluginUnavailableError(str(exc)) from exc

    return response.json().get("original")


def restore_capture(original: dict, port: int = DEFAULT_PORT, timeout: float = DEFAULT_TIMEOUT) -> bool:
    payload = {"Original": original}
    try:
        response = requests.post(f"http://localhost:{port}/capture/restore", json=payload, timeout=timeout)
        response.raise_for_status()
    except requests.RequestException as exc:
        raise PluginUnavailableError(str(exc)) from exc

    return bool(response.json().get("success"))


def get_menu_actions(after: int, port: int = DEFAULT_PORT, timeout: float = DEFAULT_TIMEOUT) -> tuple[int, list[dict]]:
    """Actions du menu radio destinées à l'app (capture, test, lineups…) au-delà du
    numéro `after` : renvoie (dernier numéro, [{"seq", "action"}, …]). Voir core/hud.py."""
    try:
        response = requests.get(f"http://localhost:{port}/menu/actions", params={"after": after}, timeout=timeout)
        response.raise_for_status()
    except requests.RequestException as exc:
        raise PluginUnavailableError(str(exc)) from exc

    data = response.json()
    return int(data.get("last", 0)), list(data.get("actions", []))


def set_hud_status(
    state: str,
    message: str,
    lineup: str = "",
    lineup_detail: str = "",
    grenade: str = "",
    port: int = DEFAULT_PORT,
    timeout: float = DEFAULT_TIMEOUT,
) -> None:
    """État de l'app affiché par le HUD en jeu (ligne d'état et lineup en cours ;
    `grenade` = type smoke/flash/he/molotov/decoy, affiché en icône)."""
    payload = {
        "State": state, "Message": message, "Lineup": lineup, "LineupDetail": lineup_detail, "Grenade": grenade,
    }
    try:
        response = requests.post(f"http://localhost:{port}/hud/status", json=payload, timeout=timeout)
        response.raise_for_status()
    except requests.RequestException as exc:
        raise PluginUnavailableError(str(exc)) from exc


def teleport_to_spawn(x: float, y: float, z: float, port: int = DEFAULT_PORT, timeout: float = DEFAULT_TIMEOUT) -> dict:
    """Téléporte sur un spawn avec l'angle d'apparition du jeu, lu par le plugin sur
    l'entité de spawn la plus proche (sinon l'angle de vue actuel est gardé).
    Renvoie {"success": joueur trouvé, "spawnAngle": angle du jeu appliqué}."""
    payload = {"X": x, "Y": y, "Z": z, "Pitch": 0, "Yaw": 0}
    try:
        response = requests.post(f"http://localhost:{port}/teleport/spawn", json=payload, timeout=timeout)
        response.raise_for_status()
    except requests.RequestException as exc:
        raise PluginUnavailableError(str(exc)) from exc

    data = response.json()
    return {"success": bool(data.get("success")), "spawnAngle": bool(data.get("spawnAngle"))}
