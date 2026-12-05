using Godot;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Models;

namespace ScenarioController;

/// <summary>
/// Pure C# Godot UI overlay for choosing a scenario JSON, picking a character,
/// configuring seed & ascension, and launching a singleplayer run directly.
/// Uses only built-in Godot nodes (no custom Godot script subclasses) so it works
/// cleanly with GodotDisabledSourceGenerators.
/// </summary>
internal sealed class ScenarioSetupOverlay
{
    private static readonly Color BgDimColor = new(0.03f, 0.04f, 0.06f, 0.78f);
    private static readonly Color PanelBgColor = new(0.09f, 0.11f, 0.15f, 0.98f);
    private static readonly Color CardBgColor = new(0.13f, 0.15f, 0.21f, 1.0f);
    private static readonly Color CardSelectedBgColor = new(0.19f, 0.25f, 0.35f, 1.0f);
    private static readonly Color BorderColor = new(0.32f, 0.37f, 0.48f, 0.9f);
    private static readonly Color AccentGold = new(0.92f, 0.76f, 0.36f, 1.0f);
    private static readonly Color TextPrimary = new(0.94f, 0.95f, 0.98f, 1.0f);
    private static readonly Color TextMuted = new(0.67f, 0.72f, 0.80f, 1.0f);
    private static readonly Color StatusOkColor = new(0.45f, 0.86f, 0.56f, 1.0f);
    private static readonly Color StatusWarnColor = new(0.95f, 0.75f, 0.34f, 1.0f);
    private static readonly Color StatusErrorColor = new(0.95f, 0.42f, 0.42f, 1.0f);
    private static readonly Color LaunchBgColor = new(0.18f, 0.45f, 0.31f, 1.0f);
    private static readonly Color LaunchHoverColor = new(0.23f, 0.56f, 0.39f, 1.0f);

    private readonly Control _root;
    private readonly Action _onClose;
    private readonly ScenarioFilePicker _filePicker;
    private readonly bool _isZh;

    private Label _statusBadge = null!;
    private Label _scenarioInfoLabel = null!;
    private Label _errorLabel = null!;
    private VBoxContainer _quickListBox = null!;
    private VBoxContainer _characterListBox = null!;
    private LineEdit _seedEdit = null!;
    private SpinBox _ascensionSpin = null!;
    private CheckBox _dreadCheck = null!;
    private Label _ascensionHintLabel = null!;
    private PanelContainer _overwriteBanner = null!;
    private CheckBox _overwriteConfirmCheck = null!;
    private Button _disableScenarioButton = null!;
    private Button _startButton = null!;
    private Button _backButton = null!;

    private readonly List<CharacterEntry> _characters = [];
    private readonly Dictionary<string, Button> _characterButtons = new(StringComparer.OrdinalIgnoreCase);
    private CharacterEntry? _selectedCharacter;
    private string? _selectedScenarioPath;
    private ScenarioDocument? _selectedScenarioDoc;
    private string? _lastValidationError;
    private bool _closed;

    public ScenarioSetupOverlay(Node parent, Action onClose)
    {
        _onClose = onClose;
        _isZh = IsChineseLocale();

        _root = new Control
        {
            Name = "ScenarioSetupRoot",
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        _root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        ApplyLocalizedFontTheme(_root);
        parent.AddChild(_root);
        _filePicker = new ScenarioFilePicker(_root, MainFile.Runtime.ScenarioDirectory);

        BuildUi();
        RefreshScenarioState();
        RefreshQuickScenarioList();
        LoadCharacters();
        UpdateDreadToggleState();
        RefreshOverwriteWarning();
        UpdateActionButtons();
    }

    public bool IsAlive => !_closed && GodotObject.IsInstanceValid(_root);

    public void FocusInitialControl()
    {
        if (!IsAlive)
            return;
        var target = GodotObject.IsInstanceValid(_startButton) && !_startButton.Disabled
            ? _startButton
            : _backButton;
        if (GodotObject.IsInstanceValid(target))
            target.CallDeferred(Control.MethodName.GrabFocus);
    }

    public void Close()
    {
        if (_closed)
            return;
        _closed = true;
        if (GodotObject.IsInstanceValid(_root))
            _root.QueueFree();
        _onClose();
    }

    private void CloseForRunLaunch()
    {
        if (_closed)
            return;
        _closed = true;
        if (GodotObject.IsInstanceValid(_root))
            _root.QueueFree();
    }

    private static bool IsChineseLocale()
    {
        try
        {
            var lang = LocManager.Instance?.Language;
            return !string.IsNullOrWhiteSpace(lang)
                   && lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    private string T(string zh, string en) => _isZh ? zh : en;

    private void BuildUi()
    {
        var backdrop = new ColorRect
        {
            Color = BgDimColor,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(backdrop);

        var center = new CenterContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(center);

        var panel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(1140, 720),
        };
        panel.AddThemeStyleboxOverride("panel", MakeBox(PanelBgColor, AccentGold, 2, 12, 24));
        center.AddChild(panel);

        var outerVBox = new VBoxContainer();
        outerVBox.AddThemeConstantOverride("separation", 16);
        panel.AddChild(outerVBox);

        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 12);
        outerVBox.AddChild(headerRow);

        var titleBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        headerRow.AddChild(titleBox);

        var titleLabel = new Label
        {
            Text = T("剧本模式 · 局内配置与直启", "Scenario Mode · Setup & Launch"),
        };
        titleLabel.AddThemeFontSizeOverride("font_size", 28);
        titleLabel.AddThemeColorOverride("font_color", AccentGold);
        titleBox.AddChild(titleLabel);

        var subtitleLabel = new Label
        {
            Text = T(
                "选择剧本 JSON、配置角色 / 种子 / 进阶，一键开始自定义剧本对局（按 ESC 返回主菜单）",
                "Select a scenario JSON, configure character / seed / ascension, and launch directly (ESC to close)"),
        };
        subtitleLabel.AddThemeFontSizeOverride("font_size", 14);
        subtitleLabel.AddThemeColorOverride("font_color", TextMuted);
        titleBox.AddChild(subtitleLabel);

        _statusBadge = new Label
        {
            VerticalAlignment = VerticalAlignment.Center,
        };
        _statusBadge.AddThemeFontSizeOverride("font_size", 15);
        headerRow.AddChild(_statusBadge);

        outerVBox.AddChild(new HSeparator());

        var columns = new HBoxContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        columns.AddThemeConstantOverride("separation", 20);
        outerVBox.AddChild(columns);

        BuildLeftScenarioColumn(columns);
        BuildRightRunSettingsColumn(columns);

        outerVBox.AddChild(new HSeparator());
        BuildBottomBar(outerVBox);
    }

    private void BuildLeftScenarioColumn(HBoxContainer parent)
    {
        var leftCol = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.05f,
        };
        leftCol.AddThemeConstantOverride("separation", 12);
        parent.AddChild(leftCol);

        var sectionTitle = new Label
        {
            Text = T("1. 剧本文件", "1. Scenario File"),
        };
        sectionTitle.AddThemeFontSizeOverride("font_size", 19);
        sectionTitle.AddThemeColorOverride("font_color", TextPrimary);
        leftCol.AddChild(sectionTitle);

        var actionRow = new HBoxContainer();
        actionRow.AddThemeConstantOverride("separation", 10);
        leftCol.AddChild(actionRow);

        var pickButton = MakeActionButton(
            T("选择剧本文件...", "Choose Scenario JSON..."),
            new Color(0.20f, 0.30f, 0.46f, 1.0f),
            new Color(0.26f, 0.38f, 0.58f, 1.0f));
        pickButton.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        pickButton.Pressed += OnChooseFilePressed;
        actionRow.AddChild(pickButton);

        _disableScenarioButton = MakeActionButton(
            T("停用剧本（恢复原版）", "Disable (Vanilla)"),
            new Color(0.32f, 0.20f, 0.20f, 1.0f),
            new Color(0.44f, 0.26f, 0.26f, 1.0f));
        _disableScenarioButton.Pressed += OnDisableScenarioPressed;
        actionRow.AddChild(_disableScenarioButton);

        var summaryCard = new PanelContainer();
        summaryCard.AddThemeStyleboxOverride("panel", MakeBox(CardBgColor, BorderColor, 1, 8, 14));
        leftCol.AddChild(summaryCard);

        var summaryBox = new VBoxContainer();
        summaryBox.AddThemeConstantOverride("separation", 6);
        summaryCard.AddChild(summaryBox);

        _scenarioInfoLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _scenarioInfoLabel.AddThemeFontSizeOverride("font_size", 14);
        _scenarioInfoLabel.AddThemeColorOverride("font_color", TextPrimary);
        summaryBox.AddChild(_scenarioInfoLabel);

        _errorLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false,
        };
        _errorLabel.AddThemeFontSizeOverride("font_size", 13);
        _errorLabel.AddThemeColorOverride("font_color", StatusErrorColor);
        summaryBox.AddChild(_errorLabel);

        var quickHeaderRow = new HBoxContainer();
        leftCol.AddChild(quickHeaderRow);

        var quickLabel = new Label
        {
            Text = T("scenarios/ 目录快捷切换", "Quick Pick from scenarios/"),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        quickLabel.AddThemeFontSizeOverride("font_size", 15);
        quickLabel.AddThemeColorOverride("font_color", TextMuted);
        quickHeaderRow.AddChild(quickLabel);

        var refreshButton = new Button
        {
            Text = T("刷新", "Refresh"),
            CustomMinimumSize = new Vector2(72, 28),
        };
        refreshButton.Pressed += RefreshQuickScenarioList;
        quickHeaderRow.AddChild(refreshButton);

        var quickScroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        leftCol.AddChild(quickScroll);

        _quickListBox = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        _quickListBox.AddThemeConstantOverride("separation", 6);
        quickScroll.AddChild(_quickListBox);
    }

    private void BuildRightRunSettingsColumn(HBoxContainer parent)
    {
        var rightCol = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.15f,
        };
        rightCol.AddThemeConstantOverride("separation", 12);
        parent.AddChild(rightCol);

        var sectionTitle = new Label
        {
            Text = T("2. 角色与开局设置", "2. Character & Run Settings"),
        };
        sectionTitle.AddThemeFontSizeOverride("font_size", 19);
        sectionTitle.AddThemeColorOverride("font_color", TextPrimary);
        rightCol.AddChild(sectionTitle);

        var charScroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        rightCol.AddChild(charScroll);

        _characterListBox = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        _characterListBox.AddThemeConstantOverride("separation", 8);
        charScroll.AddChild(_characterListBox);

        var settingsCard = new PanelContainer();
        settingsCard.AddThemeStyleboxOverride("panel", MakeBox(CardBgColor, BorderColor, 1, 8, 14));
        rightCol.AddChild(settingsCard);

        var settingsGrid = new VBoxContainer();
        settingsGrid.AddThemeConstantOverride("separation", 10);
        settingsCard.AddChild(settingsGrid);

        var seedRow = new HBoxContainer();
        seedRow.AddThemeConstantOverride("separation", 10);
        settingsGrid.AddChild(seedRow);

        var seedLabel = new Label
        {
            Text = T("种子 (Seed)", "Seed"),
            CustomMinimumSize = new Vector2(115, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        seedLabel.AddThemeFontSizeOverride("font_size", 15);
        seedRow.AddChild(seedLabel);

        _seedEdit = new LineEdit
        {
            PlaceholderText = T("留空则随机生成；剧本含 seed 时自动回填", "Leave empty for random; auto-filled from scenario"),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 36),
        };
        seedRow.AddChild(_seedEdit);

        var clearSeedBtn = new Button
        {
            Text = T("随机", "Random"),
            CustomMinimumSize = new Vector2(72, 36),
        };
        clearSeedBtn.Pressed += () => _seedEdit.Text = string.Empty;
        seedRow.AddChild(clearSeedBtn);

        var ascRow = new HBoxContainer();
        ascRow.AddThemeConstantOverride("separation", 10);
        settingsGrid.AddChild(ascRow);

        var ascLabel = new Label
        {
            Text = T("进阶 (Ascension)", "Ascension"),
            CustomMinimumSize = new Vector2(115, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ascLabel.AddThemeFontSizeOverride("font_size", 15);
        ascRow.AddChild(ascLabel);

        _ascensionSpin = new SpinBox
        {
            MinValue = 0,
            MaxValue = 10,
            Step = 1,
            Value = 0,
            CustomMinimumSize = new Vector2(120, 36),
        };
        _ascensionSpin.ValueChanged += _ => UpdateDreadToggleState();
        ascRow.AddChild(_ascensionSpin);

        _dreadCheck = new CheckBox
        {
            Text = T("恐惧模式 (Dread)", "Dread Mode"),
            Disabled = true,
            TooltipText = T("仅进阶 10 可启用恐惧模式", "Available only at Ascension 10"),
        };
        _dreadCheck.AddThemeFontSizeOverride("font_size", 14);
        ascRow.AddChild(_dreadCheck);

        _ascensionHintLabel = new Label
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _ascensionHintLabel.AddThemeFontSizeOverride("font_size", 13);
        _ascensionHintLabel.AddThemeColorOverride("font_color", TextMuted);
        settingsGrid.AddChild(_ascensionHintLabel);
    }

    private void BuildBottomBar(VBoxContainer parent)
    {
        _overwriteBanner = new PanelContainer
        {
            Visible = false,
        };
        _overwriteBanner.AddThemeStyleboxOverride(
            "panel",
            MakeBox(new Color(0.28f, 0.19f, 0.08f, 0.95f), StatusWarnColor, 1, 6, 10));
        parent.AddChild(_overwriteBanner);

        var bannerRow = new HBoxContainer();
        bannerRow.AddThemeConstantOverride("separation", 10);
        _overwriteBanner.AddChild(bannerRow);

        var warnLabel = new Label
        {
            Text = T(
                "检测到已有进行中的单人存档。开始新剧本将覆盖并删除当前存档。",
                "An active singleplayer run save exists. Starting a new run will overwrite it."),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
        };
        warnLabel.AddThemeFontSizeOverride("font_size", 14);
        warnLabel.AddThemeColorOverride("font_color", StatusWarnColor);
        bannerRow.AddChild(warnLabel);

        _overwriteConfirmCheck = new CheckBox
        {
            Text = T("确认覆盖存档", "Confirm Overwrite"),
        };
        _overwriteConfirmCheck.Toggled += _ => UpdateActionButtons();
        bannerRow.AddChild(_overwriteConfirmCheck);

        var buttonRow = new HBoxContainer();
        buttonRow.AddThemeConstantOverride("separation", 14);
        parent.AddChild(buttonRow);

        _backButton = MakeActionButton(
            T("返回主菜单 (ESC)", "Back to Main Menu (ESC)"),
            new Color(0.20f, 0.22f, 0.28f, 1.0f),
            new Color(0.27f, 0.30f, 0.38f, 1.0f));
        _backButton.CustomMinimumSize = new Vector2(210, 46);
        _backButton.Pressed += Close;
        var escShortcut = new Shortcut();
        escShortcut.Events.Add(new InputEventKey { Keycode = Key.Escape });
        _backButton.Shortcut = escShortcut;
        buttonRow.AddChild(_backButton);

        var spacer = new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        buttonRow.AddChild(spacer);

        _startButton = MakeActionButton(
            T("开始游戏", "Start Run"),
            LaunchBgColor,
            LaunchHoverColor);
        _startButton.CustomMinimumSize = new Vector2(240, 46);
        _startButton.AddThemeFontSizeOverride("font_size", 18);
        _startButton.Pressed += OnStartPressed;
        buttonRow.AddChild(_startButton);
    }

    private static void ApplyLocalizedFontTheme(Control root)
    {
        try
        {
            var lang = LocManager.Instance?.Language;
            if (string.IsNullOrWhiteSpace(lang))
                return;

            if (!FontManager.NeedsFontSubstitution(lang))
                return;

            var substituteFont = FontManager.GetSubstituteFont(lang, FontType.Regular);
            if (substituteFont != null)
            {
                root.Theme = new Theme { DefaultFont = substituteFont };
            }
        }
        catch (Exception ex)
        {
            MainFile.Logger.Warn($"ScenarioSetupOverlay font substitution skipped: {ex.Message}");
        }
    }

    private void OnChooseFilePressed()
    {
        _filePicker.OpenJsonFile(
            T("选择剧本 JSON 文件", "Select Scenario JSON File"),
            OnScenarioFileSelected);
    }

    private void OnScenarioFileSelected(string path)
    {
        if (!IsAlive)
            return;

        try
        {
            var fullPath = Path.GetFullPath(path);
            var doc = MainFile.Runtime.PreviewScenario(fullPath);
            _selectedScenarioPath = fullPath;
            _selectedScenarioDoc = doc;
            _lastValidationError = null;
            ShowError(null);
            ApplyScenarioDefaults(doc);
            RefreshScenarioState();
            RefreshQuickScenarioList();
            UpdateActionButtons();
        }
        catch (Exception ex)
        {
            _selectedScenarioPath = null;
            _selectedScenarioDoc = null;
            _lastValidationError = ex.Message;
            ShowError(T($"剧本校验失败：{ex.Message}", $"Validation failed: {ex.Message}"));
            RefreshScenarioState();
            RefreshQuickScenarioList();
            UpdateActionButtons();
        }
    }

    private void OnDisableScenarioPressed()
    {
        _selectedScenarioPath = null;
        _selectedScenarioDoc = null;
        _lastValidationError = null;
        ShowError(null);
        RefreshScenarioState();
        RefreshQuickScenarioList();
        UpdateActionButtons();
    }

    private void ApplyScenarioDefaults(ScenarioDocument doc)
    {
        var seed = doc.ResolveSeed();
        if (!string.IsNullOrWhiteSpace(seed))
            _seedEdit.Text = seed;

        if (doc.Ascension.HasValue)
        {
            var target = Math.Clamp(doc.Ascension.Value, (int)_ascensionSpin.MinValue, (int)_ascensionSpin.MaxValue);
            _ascensionSpin.Value = target;
        }
        UpdateDreadToggleState();
    }

    private void UpdateDreadToggleState()
    {
        var isAscensionTen = (int)_ascensionSpin.Value == 10;
        _dreadCheck.Disabled = !isAscensionTen;
        if (!isAscensionTen)
            _dreadCheck.ButtonPressed = false;
    }

    private void RefreshScenarioState()
    {
        var doc = _selectedScenarioDoc;
        if (doc == null)
        {
            _statusBadge.Text = T("● 尚未选择剧本", "● No Scenario Selected");
            _statusBadge.AddThemeColorOverride("font_color", TextMuted);
            _scenarioInfoLabel.Text = T(
                "请从上方「选择剧本文件...」或下方 scenarios/ 列表中点选要游玩的剧本。\n仅在点击「开始游戏」后才会将剧本绑定到本局；不会影响普通模式。",
                "Choose a scenario JSON above or from scenarios/ below.\nThe scenario only applies to runs launched here and will not affect standard runs.");
            _disableScenarioButton.Disabled = true;
            return;
        }

        _disableScenarioButton.Disabled = false;
        var stepCount = doc.Steps?.Count ?? 0;
        var eventRandCount = doc.Steps?.Count(step => step.Set?.EventRandomization != null) ?? 0;
        var relicRandCount = doc.RelicRandomization?.Count ?? 0;
        var stepRelicRandCount = doc.Steps?.Count(step => step.Set?.RelicRandomization is { Count: > 0 }) ?? 0;
        var sourcePath = _selectedScenarioPath ?? string.Empty;
        var resolvedSeed = doc.ResolveSeed() ?? T("（未指定，留空随机）", "(unspecified)");

        _statusBadge.Text = _lastValidationError == null
            ? T($"● 剧本已就绪：{doc.Id}", $"● Ready: {doc.Id}")
            : T("● 剧本校验失败", "● Validation Failed");
        _statusBadge.AddThemeColorOverride(
            "font_color",
            _lastValidationError == null ? StatusOkColor : StatusErrorColor);

        _scenarioInfoLabel.Text = _isZh
            ? $"剧本 ID：{doc.Id}\n"
              + $"文件路径：{sourcePath}\n"
              + $"步骤数：{stepCount}  |  事件随机覆写：{eventRandCount}\n"
              + $"全局特殊遗物覆写：{relicRandCount}  |  步骤遗物覆写：{stepRelicRandCount}\n"
              + $"默认种子：{resolvedSeed}"
            : $"Scenario ID: {doc.Id}\n"
              + $"File: {sourcePath}\n"
              + $"Steps: {stepCount}  |  Event Random Overrides: {eventRandCount}\n"
              + $"Global Relic Overrides: {relicRandCount}  |  Step Relic Overrides: {stepRelicRandCount}\n"
              + $"Default Seed: {resolvedSeed}";
    }

    private void RefreshQuickScenarioList()
    {
        foreach (var child in _quickListBox.GetChildren())
            child.QueueFree();

        var dir = MainFile.Runtime.ScenarioDirectory;
        if (!Directory.Exists(dir))
        {
            var empty = new Label { Text = T($"目录不存在：{dir}", $"Directory not found: {dir}") };
            empty.AddThemeColorOverride("font_color", TextMuted);
            _quickListBox.AddChild(empty);
            return;
        }

        var files = Directory.GetFiles(dir, "*.json")
            .Where(path =>
            {
                var name = Path.GetFileName(path);
                return !name.Equals("state.json", StringComparison.OrdinalIgnoreCase)
                       && !name.Equals("active.json", StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (files.Count == 0)
        {
            var empty = new Label { Text = T("scenarios/ 目录下暂无 JSON 剧本。", "No JSON files in scenarios/.") };
            empty.AddThemeColorOverride("font_color", TextMuted);
            _quickListBox.AddChild(empty);
            return;
        }

        var activeSource = _selectedScenarioPath;
        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file);
            var isCurrent = activeSource != null
                            && Path.GetFullPath(activeSource)
                                .Equals(Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase);
            ScenarioDocument? preview = null;
            string? previewError = null;
            try
            {
                preview = MainFile.Runtime.PreviewScenario(file);
            }
            catch (Exception ex)
            {
                previewError = ex.Message;
            }
            var summary = preview != null
                ? $"{fileName}  —  {preview.Id} ({preview.Steps?.Count ?? 0} steps)"
                : $"{fileName}  —  [{T("无效", "Invalid")}: {previewError}]";

            var btn = new Button
            {
                Text = isCurrent ? $"✓ {summary}" : summary,
                Alignment = HorizontalAlignment.Left,
                CustomMinimumSize = new Vector2(0, 36),
                ClipText = true,
            };
            btn.AddThemeStyleboxOverride(
                "normal",
                MakeBox(isCurrent ? CardSelectedBgColor : CardBgColor, isCurrent ? AccentGold : BorderColor, 1, 6, 8));
            btn.AddThemeStyleboxOverride(
                "hover",
                MakeBox(CardSelectedBgColor, AccentGold, 1, 6, 8));
            btn.AddThemeColorOverride("font_color", preview != null ? TextPrimary : StatusErrorColor);
            var capturedPath = file;
            btn.Pressed += () => OnScenarioFileSelected(capturedPath);
            _quickListBox.AddChild(btn);
        }
    }

    private void LoadCharacters()
    {
        _characters.Clear();
        _characterButtons.Clear();
        foreach (var child in _characterListBox.GetChildren())
            child.QueueFree();

        try
        {
            _characters.AddRange(ScenarioRunLauncher.QueryCharacters());
        }
        catch (Exception ex)
        {
            MainFile.Logger.Error($"Failed to query ModelDb.AllCharacters: {ex}");
            ShowError(T($"读取角色列表失败：{ex.Message}", $"Failed to load characters: {ex.Message}"));
            return;
        }

        foreach (var entry in _characters)
        {
            var character = entry.Model;
            var title = SafeGetCharacterTitle(character);
            var lockTag = entry.IsUnlocked ? string.Empty : T(" [未解锁 · 剧本强制可用]", " [Locked · Unlocked for Scenario]");
            var labelText = $"{title}{lockTag}\nHP {character.StartingHp}  |  Gold {character.StartingGold}  |  Max A{entry.MaxAscension}";

            var btn = new Button
            {
                Text = labelText,
                Alignment = HorizontalAlignment.Left,
                CustomMinimumSize = new Vector2(0, 58),
                ExpandIcon = true,
            };
            var icon = character.CharacterSelectIcon ?? character.IconTexture;
            if (icon != null)
                btn.Icon = icon;

            var captured = entry;
            btn.Pressed += () => SelectCharacter(captured);
            _characterButtons[character.Id.Entry] = btn;
            _characterListBox.AddChild(btn);
        }

        var defaultChar = _characters.FirstOrDefault(entry => entry.IsUnlocked);
        if (defaultChar.Model == null && _characters.Count > 0)
            defaultChar = _characters[0];
        if (defaultChar.Model != null)
            SelectCharacter(defaultChar);

        if (_selectedScenarioDoc != null)
            ApplyScenarioDefaults(_selectedScenarioDoc);
    }

    private static string SafeGetCharacterTitle(CharacterModel character)
    {
        try
        {
            var text = character.Title?.GetFormattedText();
            if (!string.IsNullOrWhiteSpace(text))
                return text;
        }
        catch
        {
            // Fallback to model entry id
        }
        return character.Id.Entry;
    }

    private void SelectCharacter(CharacterEntry entry)
    {
        _selectedCharacter = entry;
        foreach (var item in _characters)
        {
            if (!_characterButtons.TryGetValue(item.Model.Id.Entry, out var btn))
                continue;
            var isSelected = item.Model.Id == entry.Model.Id;
            var borderColor = isSelected ? AccentGold : item.Model.NameColor;
            btn.AddThemeStyleboxOverride(
                "normal",
                MakeBox(isSelected ? CardSelectedBgColor : CardBgColor, borderColor, isSelected ? 2 : 1, 8, 10));
            btn.AddThemeStyleboxOverride(
                "hover",
                MakeBox(CardSelectedBgColor, AccentGold, 2, 8, 10));
        }

        var maxAllowed = Math.Clamp(Math.Max(entry.MaxAscension, _selectedScenarioDoc?.Ascension ?? 0), 0, 10);
        _ascensionSpin.MaxValue = Math.Max(maxAllowed, 10);
        if (_selectedScenarioDoc?.Ascension is int docAsc)
        {
            _ascensionSpin.Value = Math.Clamp(docAsc, 0, 10);
        }
        else
        {
            _ascensionSpin.Value = Math.Clamp(entry.PreferredAscension, 0, 10);
        }

        _ascensionHintLabel.Text = T(
            $"角色最高已解锁：A{entry.MaxAscension}（支持 0~10）",
            $"Unlocked max: A{entry.MaxAscension} (0–10 allowed)");
        UpdateDreadToggleState();
        UpdateActionButtons();
    }

    private void RefreshOverwriteWarning()
    {
        var hasSave = ScenarioRunLauncher.HasExistingRunSave();
        _overwriteBanner.Visible = hasSave;
        if (!hasSave)
            _overwriteConfirmCheck.ButtonPressed = false;
    }

    private void ShowError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            _errorLabel.Visible = false;
            _errorLabel.Text = string.Empty;
        }
        else
        {
            _errorLabel.Visible = true;
            _errorLabel.Text = message;
        }
    }

    private void UpdateActionButtons()
    {
        var hasScenario = _selectedScenarioDoc != null && !string.IsNullOrWhiteSpace(_selectedScenarioPath);
        var hasCharacter = _selectedCharacter != null;
        var hasOverwriteBlock = _overwriteBanner.Visible && !_overwriteConfirmCheck.ButtonPressed;
        var hasValidationError = _lastValidationError != null;
        var launching = ScenarioRunLauncher.IsLaunching;

        _startButton.Disabled = !hasScenario || !hasCharacter || hasOverwriteBlock || hasValidationError || launching;
        _backButton.Disabled = launching;
        _startButton.Text = launching
            ? T("正在进入尖塔...", "Launching...")
            : T("开始游戏", "Start Run");
    }

    private async void OnStartPressed()
    {
        if (_selectedCharacter == null || string.IsNullOrWhiteSpace(_selectedScenarioPath) || ScenarioRunLauncher.IsLaunching)
            return;

        ShowError(null);
        _startButton.Disabled = true;
        _backButton.Disabled = true;
        _startButton.Text = T("正在进入尖塔...", "Launching...");

        var error = await ScenarioRunLauncher.LaunchSingleplayerRunAsync(
            _selectedScenarioPath,
            _selectedCharacter.Value.Model,
            _seedEdit.Text,
            (int)_ascensionSpin.Value,
            overwriteExistingSave: !_overwriteBanner.Visible || _overwriteConfirmCheck.ButtonPressed,
            isDreadMode: _dreadCheck.ButtonPressed && (int)_ascensionSpin.Value == 10);

        if (!IsAlive)
            return;

        if (error != null)
        {
            ShowError(error);
            RefreshOverwriteWarning();
            UpdateActionButtons();
            return;
        }

        CloseForRunLaunch();
    }

    private static Button MakeActionButton(string text, Color bg, Color hoverBg)
    {
        var btn = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(0, 38),
        };
        btn.AddThemeStyleboxOverride("normal", MakeBox(bg, BorderColor, 1, 6, 10));
        btn.AddThemeStyleboxOverride("hover", MakeBox(hoverBg, AccentGold, 1, 6, 10));
        btn.AddThemeStyleboxOverride("pressed", MakeBox(hoverBg.Darkened(0.15f), AccentGold, 1, 6, 10));
        btn.AddThemeColorOverride("font_color", TextPrimary);
        return btn;
    }

    private static StyleBoxFlat MakeBox(Color bg, Color border, int borderWidth, int radius, int padding)
    {
        var style = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = borderWidth,
            BorderWidthRight = borderWidth,
            BorderWidthTop = borderWidth,
            BorderWidthBottom = borderWidth,
            CornerRadiusTopLeft = radius,
            CornerRadiusTopRight = radius,
            CornerRadiusBottomLeft = radius,
            CornerRadiusBottomRight = radius,
            ContentMarginLeft = padding,
            ContentMarginRight = padding,
            ContentMarginTop = padding,
            ContentMarginBottom = padding,
        };
        return style;
    }
}
