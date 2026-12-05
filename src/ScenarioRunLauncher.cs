using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Unlocks;

namespace ScenarioController;

internal readonly record struct CharacterEntry(
    CharacterModel Model,
    bool IsUnlocked,
    int MaxAscension,
    int PreferredAscension);

internal static class ScenarioRunLauncher
{
    private static int _launching;

    public static bool IsLaunching => Volatile.Read(ref _launching) != 0;

    public static bool HasExistingRunSave()
    {
        try
        {
            return SaveManager.Instance.HasRunSave;
        }
        catch
        {
            return false;
        }
    }

    public static List<CharacterEntry> QueryCharacters()
    {
        var unlockState = SaveManager.Instance.GenerateUnlockStateFromProgress();
        var unlockedIds = unlockState.Characters.Select(character => character.Id).ToHashSet();
        var progress = SaveManager.Instance.Progress;

        var entries = new List<CharacterEntry>();
        foreach (var character in ModelDb.AllCharacters)
        {
            var stats = progress.GetOrCreateCharacterStats(character.Id);
            entries.Add(new CharacterEntry(
                character,
                unlockedIds.Contains(character.Id),
                stats.MaxAscension,
                stats.PreferredAscension));
        }
        return entries;
    }

    public static async Task<string?> LaunchSingleplayerRunAsync(
        string scenarioPath,
        CharacterModel selectedCharacter,
        string? rawSeed,
        int ascensionLevel,
        bool overwriteExistingSave,
        bool isDreadMode = false)
    {
        if (string.IsNullOrWhiteSpace(scenarioPath))
            return "请先选择一个剧本文件。";
        if (Interlocked.CompareExchange(ref _launching, 1, 0) != 0)
            return "正在启动游戏，请稍候…";

        var launched = false;
        try
        {
            var game = NGame.Instance;
            if (game == null)
                return "无法获取游戏主实例（NGame.Instance 为空）。";

            // Validate and arm before deleting any existing save so invalid JSON never wipes saves.
            MainFile.Runtime.ArmScenarioForNextRun(scenarioPath);

            var clampedAscension = Math.Clamp(ascensionLevel, 0, 10);
            var effectiveDread = isDreadMode && clampedAscension == 10;
            var gameMode = effectiveDread ? GameMode.Dread : GameMode.Standard;
            var canonicalSeed = string.IsNullOrWhiteSpace(rawSeed)
                ? SeedHelper.GetRandomSeed(null, SeedHelper.seedDefaultLength)
                : SeedHelper.CanonicalizeSeed(rawSeed.Trim());

            if (SaveManager.Instance.HasRunSave)
            {
                if (!overwriteExistingSave)
                {
                    MainFile.Runtime.CancelPendingScenario();
                    return "检测到已有进行中的单人存档，请先确认覆盖后再开始。";
                }
                SaveManager.Instance.DeleteCurrentRun();
            }

            var progressUnlock = SaveManager.Instance.GenerateUnlockStateFromProgress();
            var isUnlocked = progressUnlock.Characters.Any(character => character.Id == selectedCharacter.Id);
            var unlockState = isUnlocked ? progressUnlock : UnlockState.all;

            var acts = ResolveVanillaActs(canonicalSeed);
            var player = Player.CreateForNewRun(selectedCharacter, unlockState, 1UL);

            MainFile.Logger.Info(
                $"Launching scenario run: character={selectedCharacter.Id.Entry}, seed={canonicalSeed}, ascension={clampedAscension}, mode={gameMode}, act1={acts[0].Id.Entry}, scenarioPath={scenarioPath}");

            NAudioManager.Instance?.StopMusic();
            if (!string.IsNullOrWhiteSpace(player.Character.CharacterTransitionSfx))
            {
                SfxCmd.Play(player.Character.CharacterTransitionSfx, 1f);
            }
            await game.Transition.FadeOut(0.8f, player.Character.CharacterSelectTransitionPath, null);

            await game.StartNewSingleplayerRun(
                player,
                shouldSave: true,
                acts,
                Array.Empty<ModifierModel>(),
                canonicalSeed,
                gameMode,
                isCustomGame: false,
                ascensionLevel: clampedAscension,
                dailyTime: null);

            launched = true;
            return null;
        }
        catch (Exception ex)
        {
            MainFile.Logger.Error($"ScenarioRunLauncher failed: {ex}");
            try
            {
                if (NGame.Instance?.Transition != null)
                    await NGame.Instance.Transition.FadeIn(0.4f);
            }
            catch
            {
                // Ignore secondary fade errors
            }
            return $"开局失败：{ex.Message}";
        }
        finally
        {
            if (!launched)
                MainFile.Runtime.CancelPendingScenario();
            Interlocked.Exchange(ref _launching, 0);
        }
    }

    private static List<ActModel> ResolveVanillaActs(string canonicalSeed)
    {
        var actRng = new Rng(StringHelper.GetDeterministicHashCode(canonicalSeed), "act_selection");
        var act1Pool = new ActModel[] { ModelDb.Act<Overgrowth>(), ModelDb.Act<Underdocks>() };
        var act2Pool = new ActModel[] { ModelDb.Act<Hive>() };
        var act3Pool = new ActModel[] { ModelDb.Act<Glory>() };
        return
        [
            actRng.NextItem(act1Pool)!,
            actRng.NextItem(act2Pool)!,
            actRng.NextItem(act3Pool)!,
        ];
    }
}
