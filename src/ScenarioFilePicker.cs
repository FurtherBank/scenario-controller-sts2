using Godot;

namespace ScenarioController;

/// <summary>
/// Opens a native OS file picker when supported (e.g. macOS) and falls back to
/// Godot's built-in FileDialog otherwise. Callbacks are always marshaled back to
/// the Godot main thread via CallDeferred.
/// </summary>
internal sealed class ScenarioFilePicker
{
    private static readonly string[] JsonFilters = ["*.json ; Scenario JSON"];
    private readonly Node _host;
    private FileDialog? _fallbackDialog;
    private Action<string>? _pendingOnSelected;
    private Action? _pendingOnCanceled;
    private string _lastDirectory;

    public ScenarioFilePicker(Node host, string initialDirectory)
    {
        _host = host;
        _lastDirectory = Directory.Exists(initialDirectory)
            ? initialDirectory
            : System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
    }

    public void OpenJsonFile(string title, Action<string> onSelected, Action? onCanceled = null)
    {
        _pendingOnSelected = onSelected;
        _pendingOnCanceled = onCanceled;

        var startDir = Directory.Exists(_lastDirectory)
            ? _lastDirectory
            : MainFile.Runtime.ScenarioDirectory;

        if (DisplayServer.HasFeature(DisplayServer.Feature.NativeDialogFile))
        {
            try
            {
                var callback = Callable.From<bool, string[], int>(OnNativeDialogClosed);
                var err = DisplayServer.FileDialogShow(
                    title,
                    startDir,
                    string.Empty,
                    false,
                    DisplayServer.FileDialogMode.OpenFile,
                    JsonFilters,
                    callback);
                if (err == Error.Ok)
                    return;
                MainFile.Logger.Warn($"Native file dialog returned {err}; falling back to Godot FileDialog.");
            }
            catch (Exception ex)
            {
                MainFile.Logger.Warn($"Native file dialog failed ({ex.Message}); falling back to Godot FileDialog.");
            }
        }

        OpenFallbackDialog(title, startDir);
    }

    private void OnNativeDialogClosed(bool status, string[] selectedPaths, int _)
    {
        var chosen = status && selectedPaths is { Length: > 0 } ? selectedPaths[0] : null;
        Callable.From(() => DispatchResult(chosen)).CallDeferred();
    }

    private void OpenFallbackDialog(string title, string startDir)
    {
        if (_fallbackDialog == null || !GodotObject.IsInstanceValid(_fallbackDialog))
        {
            _fallbackDialog = new FileDialog
            {
                Access = FileDialog.AccessEnum.Filesystem,
                FileMode = FileDialog.FileModeEnum.OpenFile,
                UseNativeDialog = false,
                Filters = JsonFilters,
            };
            _fallbackDialog.FileSelected += path => DispatchResult(path);
            _fallbackDialog.Canceled += () => DispatchResult(null);
            _host.AddChild(_fallbackDialog);
        }

        _fallbackDialog.Title = title;
        _fallbackDialog.CurrentDir = startDir;
        _fallbackDialog.PopupCentered(new Vector2I(900, 620));
    }

    private void DispatchResult(string? path)
    {
        var onSelected = _pendingOnSelected;
        var onCanceled = _pendingOnCanceled;
        _pendingOnSelected = null;
        _pendingOnCanceled = null;

        if (!string.IsNullOrWhiteSpace(path))
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                _lastDirectory = dir;
            onSelected?.Invoke(path);
        }
        else
        {
            onCanceled?.Invoke();
        }
    }
}
