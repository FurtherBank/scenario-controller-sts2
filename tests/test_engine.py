import json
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


if __name__ == "__main__":
    test_direct_control_sequence()
    test_map_node_match()
    test_schema_round_trip()
    print("Scenario Controller engine tests passed")
