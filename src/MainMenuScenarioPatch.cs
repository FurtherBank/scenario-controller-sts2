using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;

namespace ScenarioController;

/// <summary>
/// Injects a "Scenario Mode" button into the main menu by cloning SettingsButton,
/// wiring focus/release signals, and opening ScenarioSetupOverlay.
/// </summary>
[HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
internal static class MainMenuScenarioPatch
{
    private const string ScenarioButtonName = "ScenarioButton";

    private static readonly MethodInfo? FocusedCallback =
        AccessTools.Method(typeof(NMainMenu), "MainMenuButtonFocused", [typeof(NMainMenuTextButton)]);
    private static readonly MethodInfo? UnfocusedCallback =
        AccessTools.Method(typeof(NMainMenu), "MainMenuButtonUnfocused", [typeof(NMainMenuTextButton)]);

    private static ScenarioSetupOverlay? _activeOverlay;

    private static void Postfix(NMainMenu __instance)
    {
        try
        {
            var buttonContainer = __instance.GetNodeOrNull<Node>("MainMenuTextButtons");
            if (buttonContainer == null)
            {
                MainFile.Logger.Warn("MainMenuScenarioPatch: MainMenuTextButtons not found.");
                return;
            }

            if (buttonContainer.GetNodeOrNull<Node>(ScenarioButtonName) != null)
                return;

            var template = buttonContainer.GetNodeOrNull<NMainMenuTextButton>("SettingsButton");
            if (template == null)
            {
                MainFile.Logger.Warn("MainMenuScenarioPatch: SettingsButton template not found.");
                return;
            }

            const int duplicateFlags = (int)(Node.DuplicateFlags.Groups
                                             | Node.DuplicateFlags.Scripts
                                             | Node.DuplicateFlags.UseInstantiation);
            if (template.Duplicate(duplicateFlags) is not NMainMenuTextButton scenarioBtn)
            {
                MainFile.Logger.Warn("MainMenuScenarioPatch: Failed to duplicate SettingsButton.");
                return;
            }

            scenarioBtn.Name = ScenarioButtonName;
            buttonContainer.AddChild(scenarioBtn);

            var settingsIndex = template.GetIndex();
            if (settingsIndex >= 0)
                buttonContainer.MoveChild(scenarioBtn, settingsIndex);

            SetButtonLabel(scenarioBtn);

            scenarioBtn.Connect(
                NClickableControl.SignalName.Released,
                Callable.From<NButton>(_ => OpenScenarioSetup(__instance, scenarioBtn)));

            scenarioBtn.Connect(
                NClickableControl.SignalName.Focused,
                Callable.From<NClickableControl>(_ => InvokeFocusHandler(__instance, FocusedCallback, scenarioBtn)));

            scenarioBtn.Connect(
                NClickableControl.SignalName.Unfocused,
                Callable.From<NClickableControl>(_ => InvokeFocusHandler(__instance, UnfocusedCallback, scenarioBtn)));

            MainFile.Logger.Info("Injected Scenario Mode button into NMainMenu.");
        }
        catch (Exception ex)
        {
            MainFile.Logger.Error($"MainMenuScenarioPatch failed: {ex}");
        }
    }

    private static void SetButtonLabel(NMainMenuTextButton button)
    {
        var isZh = false;
        try
        {
            var lang = LocManager.Instance?.Language;
            isZh = !string.IsNullOrWhiteSpace(lang)
                   && lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            isZh = true;
        }

        var text = isZh ? "剧本模式" : "Scenario Mode";
        if (button.label != null)
        {
            button.label.SetTextAutoSize(text);
        }
    }

    private static void InvokeFocusHandler(NMainMenu menu, MethodInfo? method, NMainMenuTextButton button)
    {
        if (method == null)
            return;
        try
        {
            method.Invoke(menu, [button]);
        }
        catch
        {
            // Ignore focus sound/animation errors
        }
    }

    private static void OpenScenarioSetup(NMainMenu menu, NMainMenuTextButton scenarioBtn)
    {
        if (_activeOverlay != null && _activeOverlay.IsAlive)
            return;

        var buttonContainer = menu.GetNodeOrNull<CanvasItem>("MainMenuTextButtons");
        var previousVisible = buttonContainer?.Visible ?? true;
        if (buttonContainer != null)
            buttonContainer.Visible = false;

        try
        {
            menu.EnableBackstop();
            ActiveScreenContext.Instance.Update();
        }
        catch (Exception ex)
        {
            MainFile.Logger.Warn($"EnableBackstop/ActiveScreenContext warning: {ex.Message}");
        }

        _activeOverlay = new ScenarioSetupOverlay(menu, () =>
        {
            _activeOverlay = null;
            if (!GodotObject.IsInstanceValid(menu))
                return;
            if (buttonContainer != null && GodotObject.IsInstanceValid(buttonContainer))
                buttonContainer.Visible = previousVisible;
            try
            {
                menu.DisableBackstop();
                ActiveScreenContext.Instance.Update();
            }
            catch (Exception ex)
            {
                MainFile.Logger.Warn($"DisableBackstop/ActiveScreenContext warning: {ex.Message}");
            }
            if (GodotObject.IsInstanceValid(scenarioBtn))
                scenarioBtn.CallDeferred(Control.MethodName.GrabFocus);
        });
        _activeOverlay.FocusInitialControl();
    }
}
