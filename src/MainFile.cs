using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace ScenarioController;

[ModInitializer(nameof(Initialize))]
public static class MainFile
{
    public const string ModId = "ScenarioController";
    public static Logger Logger { get; } = new(ModId, LogType.Generic);
    public static ScenarioRuntime Runtime { get; private set; } = null!;
    private static ScenarioHooks Hooks { get; set; } = null!;

    public static void Initialize()
    {
        Runtime = new ScenarioRuntime(new ScenarioStore());
        // Run-state hook registration can invoke the factory more than once over
        // a game's lifetime. AbstractModel instances register their model ID, so
        // reuse one hook object instead of constructing duplicate registrations.
        Hooks = new ScenarioHooks();
        new Harmony(ModId).PatchAll(typeof(MainFile).Assembly);
        ModHelper.SubscribeForRunStateHooks(ModId, _ => [Hooks]);
        Logger.Info("Scenario Controller initialized. Use the example JSON or a file in the ScenarioController/scenarios directory.");
    }
}
