import json
import subprocess
import sys
import tempfile
from pathlib import Path


def load_document(path):
    data = json.loads(Path(path).read_text())
    assert data["schemaVersion"] == 1
    assert data["policy"]["unmatched"] in {"vanilla", "error"}
    ids = [step["id"] for step in data["steps"]]
    assert len(ids) == len(set(ids))
    return data


def resolve(doc, state, ctx):
    visits = state.setdefault("visits", {})
    visits[ctx["roomType"]] = visits.get(ctx["roomType"], 0) + 1
    ctx = dict(ctx, visitIndex=visits[ctx["roomType"]])
    applied = set(state.setdefault("applied", []))
    matches = []
    for step in doc["steps"]:
        if step["id"] in applied:
            continue
        w = step["when"]
        if ctx["act"] != 0 and w.get("act") is not None and w["act"] != ctx["act"]: continue
        if ctx["floor"] != 0 and w.get("floor") is not None and w["floor"] != ctx["floor"]: continue
        if w.get("row") is not None and w["row"] != ctx.get("row"): continue
        if w.get("column") is not None and w["column"] != ctx.get("column"): continue
        if w.get("roomType") is not None and w["roomType"] != ctx["roomType"]: continue
        if w.get("visitIndex") is not None and w["visitIndex"] != ctx["visitIndex"]: continue
        matches.append(step)
    if not matches:
        return None
    assert len(matches) == 1
    applied.add(matches[0]["id"])
    state["applied"] = list(applied)
    return matches[0]["set"]


def test_direct_control_sequence():
    doc = load_document(Path(__file__).parents[1] / "scenarios/example.json")
    state = {}
    assert resolve(doc, state, {"act": 1, "floor": 3, "roomType": "unknown"})["event"] == "hungry_for_mushrooms"
    state = {}
    assert resolve(doc, state, {"act": 0, "floor": 0, "roomType": "unknown"})["event"] == "hungry_for_mushrooms"
    assert resolve(doc, state, {"act": 1, "floor": 5, "roomType": "card_reward"})["cards"] == ["pommel_strike", "shrug_it_off", "inflame"]
    shop = resolve(doc, state, {"act": 1, "floor": 7, "roomType": "shop"})["shop"]
    assert shop["cards"][0]["id"] == "feel_no_pain"
    assert resolve(doc, state, {"act": 1, "floor": 9, "roomType": "monster"}) is None


def test_map_node_match():
    doc = {"schemaVersion": 1, "policy": {"unmatched": "vanilla"}, "steps": [
        {"id": "node", "when": {"act": 1, "row": 3, "column": 0, "roomType": "shop"}, "set": {"shop": {}}}
    ]}
    assert resolve(doc, {}, {"act": 1, "floor": 4, "row": 3, "column": 0, "roomType": "shop"})["shop"] == {}
    assert resolve(doc, {}, {"act": 1, "floor": 4, "row": 3, "column": 1, "roomType": "shop"}) is None


def test_schema_round_trip():
    doc = load_document(Path(__file__).parents[1] / "scenarios/example.json")
    with tempfile.TemporaryDirectory() as tmp:
        out = Path(tmp) / "copy.json"
        out.write_text(json.dumps(doc, indent=2))
        assert json.loads(out.read_text()) == doc


def run_validator(doc):
    validator = Path(__file__).parents[1] / "skills/sts2-scenario-author/scripts/validate_scenario.py"
    with tempfile.TemporaryDirectory() as tmp:
        path = Path(tmp) / "scenario.json"
        path.write_text(json.dumps(doc, ensure_ascii=False, indent=2), encoding="utf-8")
        return subprocess.run(
            [sys.executable, str(validator), "validate", str(path)],
            capture_output=True,
            text=True,
        )


def test_randomization_validation_valid_and_invalid_cases():
    valid_doc = {
        "schemaVersion": 1,
        "id": "randomization-comprehensive",
        "gameVersion": "0.114.0",
        "policy": {"unmatched": "vanilla", "conflict": "error", "strictIds": True},
        "relicRandomization": {
            "TOY_BOX": {"relics": ["AKABEKO", "ANCHOR", "BAG_OF_MARBLES"]},
            "NEOWS_BONES": {"relics": ["WINGED_BOOTS", "GOLDEN_PEARL"], "curses": ["REGRET"]},
            "SMALL_CAPSULE": {"relics": ["LANTERN"]},
            "LARGE_CAPSULE": {"relics": ["VAJRA", "PEN_NIB"]},
        },
        "steps": [
            {
                "id": "s-doll",
                "when": {"act": 2, "roomType": "unknown", "visitIndex": 1},
                "set": {
                    "event": "DOLL_ROOM",
                    "eventRandomization": {
                        "dolls": ["BING_BONG", "DAUGHTER_OF_THE_WIND", "MR_STRUGGLES"]
                    },
                },
            },
            {
                "id": "s-tinker",
                "when": {"act": 3, "roomType": "unknown", "visitIndex": 1},
                "set": {
                    "event": "TINKER_TIME",
                    "eventRandomization": {
                        "tinkerTimeCardTypes": ["ATTACK", "SKILL"],
                        "tinkerTimeRiders": ["SAPPING", "VIOLENCE", "ENERGIZED", "WISDOM"],
                    },
                },
            },
            {
                "id": "s-trial",
                "when": {"act": 3, "roomType": "unknown", "visitIndex": 2},
                "set": {
                    "event": "TRIAL",
                    "eventRandomization": {
                        "trialCase": "MERCHANT",
                        "relics": ["AKABEKO", "ANCHOR"],
                    },
                },
            },
            {
                "id": "s-museum",
                "when": {"act": 2, "roomType": "unknown", "visitIndex": 2},
                "set": {
                    "event": "MUSEUM_OF_TORTURE",
                    "eventRandomization": {
                        "museumExhibit": "THUMBSCREW",
                        "curses": ["CLUMSY"],
                    },
                    "relicRandomization": {
                        "SMALL_CAPSULE": {"relics": ["AKABEKO"]},
                    },
                },
            },
        ],
    }
    res = run_validator(valid_doc)
    assert res.returncode == 0, f"Expected valid doc to pass: {res.stdout}\n{res.stderr}"

    invalid_doll = json.loads(json.dumps(valid_doc))
    invalid_doll["steps"][0]["set"]["eventRandomization"]["dolls"] = ["FABLE"]
    assert run_validator(invalid_doll).returncode != 0

    invalid_curse = json.loads(json.dumps(valid_doc))
    invalid_curse["relicRandomization"]["NEOWS_BONES"]["curses"] = ["ASCENDERS_BANE"]
    assert run_validator(invalid_curse).returncode != 0

    invalid_rider = json.loads(json.dumps(valid_doc))
    invalid_rider["steps"][1]["set"]["eventRandomization"] = {
        "tinkerTimeCardTypes": ["ATTACK"],
        "tinkerTimeRiders": ["ENERGIZED"],
    }
    assert run_validator(invalid_rider).returncode != 0

    invalid_exhibit = json.loads(json.dumps(valid_doc))
    invalid_exhibit["steps"][3]["set"]["eventRandomization"]["museumExhibit"] = "AKABEKO"
    assert run_validator(invalid_exhibit).returncode != 0

    invalid_empty_top_relic_rand = json.loads(json.dumps(valid_doc))
    invalid_empty_top_relic_rand["relicRandomization"] = {}
    assert run_validator(invalid_empty_top_relic_rand).returncode != 0

    invalid_empty_step_relic_rand = json.loads(json.dumps(valid_doc))
    invalid_empty_step_relic_rand["steps"][3]["set"]["relicRandomization"] = {}
    assert run_validator(invalid_empty_step_relic_rand).returncode != 0

    valid_transform_doc = json.loads(json.dumps(valid_doc))
    valid_transform_doc["transformQueues"] = {
        "includeCombat": True,
        "character": ["OFFERING", "OFFERING", None, "CORRUPTION"],
        "colorless": ["APOTHEOSIS"],
        "curse": ["CLUMSY"],
        "status": ["WOUND"],
    }
    res_tf = run_validator(valid_transform_doc)
    assert res_tf.returncode == 0, f"Expected valid transformQueues doc to pass: {res_tf.stdout}\n{res_tf.stderr}"

    invalid_empty_tf = json.loads(json.dumps(valid_doc))
    invalid_empty_tf["transformQueues"] = {}
    assert run_validator(invalid_empty_tf).returncode != 0

    invalid_false_only_tf = json.loads(json.dumps(valid_doc))
    invalid_false_only_tf["transformQueues"] = {"includeCombat": False}
    assert run_validator(invalid_false_only_tf).returncode != 0

    invalid_unknown_key_tf = json.loads(json.dumps(valid_doc))
    invalid_unknown_key_tf["transformQueues"] = {"unknownPool": ["OFFERING"]}
    assert run_validator(invalid_unknown_key_tf).returncode != 0

    invalid_card_tf = json.loads(json.dumps(valid_doc))
    invalid_card_tf["transformQueues"] = {"character": ["NOT_A_REAL_CARD_ID"]}
    assert run_validator(invalid_card_tf).returncode != 0


if __name__ == "__main__":
    test_direct_control_sequence()
    test_map_node_match()
    test_schema_round_trip()
    test_randomization_validation_valid_and_invalid_cases()
    print("Scenario Controller engine tests passed")
