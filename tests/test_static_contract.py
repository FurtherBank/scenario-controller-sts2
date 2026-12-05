import json
from pathlib import Path

ROOT = Path(__file__).parents[1]
HOOKS = (ROOT / "src/ScenarioHooks.cs").read_text()
MODELS = (ROOT / "src/ScenarioModels.cs").read_text()
SCOPE = (ROOT / "src/RandomizationScope.cs").read_text()


def test_model_hook_shape_matches_singleton_model_contract():
    assert "BeforeRoomEntered(AbstractRoom room)" in HOOKS
    assert "ModifyNextEvent(EventModel currentEvent)" in HOOKS
    assert "TryModifyCardRewardOptions(\n        Player player," in HOOKS
    assert "ModifyMerchantCardPool(\n        Player player," in HOOKS
    assert "IRunState" not in HOOKS


def test_import_export_surface_exists():
    runtime = (ROOT / "src/ScenarioRuntime.cs").read_text()
    assert "active.json" in runtime
    assert "ExportActive" in runtime
    assert "SaveState" in (ROOT / "src/ScenarioStore.cs").read_text()


def test_randomization_runtime_and_schema_contract():
    assert "Dictionary<string, ScenarioRelicRandomization>? RelicRandomization" in MODELS
    assert "List<string>? TinkerTimeCardTypes" in MODELS
    assert "AsyncLocal<ImmutableStack<RandomizationScope>>" in SCOPE
    assert "ConditionalWeakTable<EventModel, RandomizationScope>" in SCOPE
    for marker in (
        "EventBeginPatch",
        "EventChooseOrFinishPatch",
        "RelicObtainPatch",
        "RelicFactoryPullPatch",
        "PotionFactoryCreateRandomPatch",
        "CursePoolUnlockedCardsPatch",
        "NeowsBonesRelicPoolPatch",
        "MuseumOfTortureVarsPatch",
        "TrialAcceptPatch",
        "DollRoomChooseRandomPatch",
        "DollRoomSetEventStatePatch",
        "TinkerTimeChooseCardTypePatch",
        "TinkerTimeChooseRiderEffectPatch",
        "CardFactoryTransformDefaultPatch",
        "CardFactoryTransformWithOptionsPatch",
    ):
        assert marker in HOOKS, f"Missing patch {marker}"

    root_schema = json.loads((ROOT / "schema/scenario.schema.json").read_text(encoding="utf-8"))
    skill_schema = json.loads(
        (ROOT / "skills/sts2-scenario-author/references/scenario.schema.json").read_text(encoding="utf-8")
    )
    assert root_schema == skill_schema, "Root schema and skill schema must match"
    assert "relicRandomization" in root_schema["properties"]
    assert "relicRandomization" in root_schema["$defs"]["set"]["properties"]
    assert "transformQueues" in root_schema["properties"]
    assert set(root_schema["$defs"]["transformQueues"]["properties"].keys()) == {
        "includeCombat",
        "character",
        "colorless",
        "curse",
        "status",
    }
    assert "tinkerTimeCardTypes" in root_schema["$defs"]["eventRandomization"]["properties"]
    assert set(root_schema["$defs"]["eventRandomization"]["properties"]["dolls"]["items"]["enum"]) == {
        "DAUGHTER_OF_THE_WIND",
        "MR_STRUGGLES",
        "BING_BONG",
    }
    assert set(root_schema["$defs"]["eventRandomization"]["properties"]["museumExhibit"]["enum"]) == {
        "OBSIDIAN_VICE",
        "THUMBSCREW",
        "TORMENTOUS_COLLAR",
    }

    catalog = json.loads(
        (ROOT / "skills/sts2-scenario-author/references/catalog.json").read_text(encoding="utf-8")
    )
    relic_ids = {item["id"] for item in catalog["relics"]}
    assert "FABLE" not in relic_ids
    for required_id in (
        "BING_BONG",
        "DAUGHTER_OF_THE_WIND",
        "MR_STRUGGLES",
        "OBSIDIAN_VICE",
        "THUMBSCREW",
        "TORMENTOUS_COLLAR",
    ):
        assert required_id in relic_ids, f"Missing {required_id} in catalog relics"
        assert required_id.lower() in catalog["names"]["relics"], f"Missing {required_id} in catalog names.relics"


if __name__ == "__main__":
    test_model_hook_shape_matches_singleton_model_contract()
    test_import_export_surface_exists()
    test_randomization_runtime_and_schema_contract()
    print("Static contract tests passed")
