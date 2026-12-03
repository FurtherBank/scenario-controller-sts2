from pathlib import Path

ROOT = Path(__file__).parents[1]
HOOKS = (ROOT / "src/ScenarioHooks.cs").read_text()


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


if __name__ == "__main__":
    test_model_hook_shape_matches_singleton_model_contract()
    test_import_export_surface_exists()
    print("Static contract tests passed")
