using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using SCOverlay.Core.Domain;
using SCOverlay.Core.Input;
using SCOverlay.Core.Profiles;
using SCOverlay.Input;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;

namespace SCOverlay.App;

public partial class MainWindow
{
    private readonly ObservableCollection<BindingActionRow> bindingRows = new();
    private CancellationTokenSource? captureCancellation;
    private BindingActionRow? bindingStatusRow;
    private string? bindingStatusProfileId;

    private void RefreshBindingUi()
    {
        if (bindingStatusProfileId is not null && bindingStatusProfileId != profile.Id)
        {
            ShowBindingStatus(string.Empty);
        }

        if (InputSourcesGrid.ItemsSource is null)
        {
            InputSourcesGrid.ItemsSource = bindingRows;
        }

        Dictionary<string, InputSource> sources = profile.InputSources
            .ToDictionary(source => source.Id, StringComparer.OrdinalIgnoreCase);
        BindingActionRow[] rows = profile.InputSources
            .Where(source => !ProfileEditor.IsGeneratedBindingSource(source))
            .Select(action => CreateBindingRow(action, sources))
            .ToArray();

        if (!bindingRows.Select(row => row.Id).SequenceEqual(rows.Select(row => row.Id), StringComparer.OrdinalIgnoreCase))
        {
            bindingRows.Clear();
            foreach (BindingActionRow row in rows)
            {
                bindingRows.Add(row);
            }

            return;
        }

        for (int i = 0; i < rows.Length; i++)
        {
            BindingActionRow old = bindingRows[i];
            BindingActionRow current = rows[i];
            if (old.DisplayName != current.DisplayName ||
                !old.Joystick.HasSameBindings(current.Joystick) ||
                !old.KeyboardMouse.HasSameBindings(current.KeyboardMouse))
            {
                bindingRows[i] = current;
            }
        }
    }

    private BindingActionRow CreateBindingRow(InputSource action, IReadOnlyDictionary<string, InputSource> sources)
    {
        var inputs = new List<PhysicalBinding>();
        var keyPairs = new List<BindingRemoval>();
        CollectPhysicalBindings(action, action, null, false, string.Empty, sources,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase), inputs, keyPairs);

        PhysicalBinding[] joystick = inputs.Where(input => input.Capture.Device == InputCaptureDevice.Joystick).ToArray();
        PhysicalBinding[] keyboardMouse = inputs.Where(input => input.Capture.Device == InputCaptureDevice.KeyboardMouse).ToArray();
        InputSourceKind? joystickKind = ProfileEditor.CanChangeInputSourceKind(profile, action.Id) ? null : action.Kind;
        var joystickButton = new CaptureTarget(action.Id, null, InputCaptureDevice.Joystick, joystickKind,
            joystick.Length == 0 ? "Bind" : "Add binding", action.DisplayName);

        CaptureTarget[] keyboardMouseButtons = action.Kind == InputSourceKind.Axis
            ? new[]
            {
                new CaptureTarget(action.Id, null, InputCaptureDevice.KeyboardMouse, InputSourceKind.Button,
                    "Bind negative", $"{action.DisplayName} (negative)", Negative: true),
                new CaptureTarget(action.Id, null, InputCaptureDevice.KeyboardMouse, InputSourceKind.Button,
                    "Bind positive", $"{action.DisplayName} (positive)")
            }
            : new[]
            {
                new CaptureTarget(action.Id, null, InputCaptureDevice.KeyboardMouse, InputSourceKind.Button,
                    keyboardMouse.Length == 0 ? "Bind" : "Add binding", action.DisplayName)
            };

        return new BindingActionRow(action.Id, action.DisplayName,
            new BindingCell(joystick, new[] { joystickButton }, Array.Empty<BindingRemoval>()),
            new BindingCell(keyboardMouse, keyboardMouseButtons, keyPairs));
    }

    private void CollectPhysicalBindings(
        InputSource source, InputSource rowAction, string? parentId, bool canRemove, string direction,
        IReadOnlyDictionary<string, InputSource> sources, HashSet<string> visiting,
        List<PhysicalBinding> inputs, List<BindingRemoval> keyPairs)
    {
        if (!visiting.Add(source.Id))
        {
            return;
        }

        switch (source)
        {
            case VirtualButtonAxisInputSource axis:
                CollectChild(axis.NegativeButtonSourceId, null, false, "Negative");
                CollectChild(axis.PositiveButtonSourceId, null, false, "Positive");
                if (canRemove && parentId is not null)
                {
                    keyPairs.Add(new BindingRemoval(parentId, axis.Id, "Remove button pair", rowAction.DisplayName));
                }

                break;
            case CompositeAxisInputSource axis:
                foreach (AxisComponent component in axis.Components)
                {
                    string componentDirection = component.SourceKind == InputSourceKind.Button
                        ? (component.Invert ? "Negative" : "Positive")
                        : string.Empty;
                    CollectChild(component.SourceId, axis.Id, axis.Components.Count > 1, componentDirection);
                }

                break;
            case CompositeButtonInputSource button:
                foreach (string sourceId in button.SourceIds)
                {
                    CollectChild(sourceId, button.Id, button.SourceIds.Count > 1, string.Empty);
                }

                break;
            default:
                string label = FormatPhysicalBinding(source);
                string displayName = rowAction.DisplayName;
                if (direction.Length > 0)
                {
                    label = $"{direction} · {label}";
                    displayName = $"{displayName} ({direction.ToLowerInvariant()})";
                }

                InputCaptureDevice device = source is JoystickAxisInputSource or JoystickButtonInputSource
                    ? InputCaptureDevice.Joystick
                    : InputCaptureDevice.KeyboardMouse;
                var target = new CaptureTarget(rowAction.Id, source.Id, device, source.Kind, label, displayName);
                inputs.Add(new PhysicalBinding(target, parentId, canRemove, source is JoystickAxisInputSource,
                    source is JoystickAxisInputSource { Invert: true }));
                break;
        }

        visiting.Remove(source.Id);

        void CollectChild(string id, string? ownerId, bool removable, string childDirection)
        {
            if (sources.TryGetValue(id, out InputSource? child))
            {
                CollectPhysicalBindings(child, rowAction, ownerId, removable,
                    direction.Length > 0 ? direction : childDirection, sources, visiting, inputs, keyPairs);
            }
        }
    }

    private string FormatPhysicalBinding(InputSource source) => source switch
    {
        KeyboardKeyInputSource keyboard => keyboard.Key,
        MouseButtonInputSource mouse => $"Mouse {mouse.Button}",
        JoystickAxisInputSource axis => $"Axis {axis.AxisIndex} · {FormatDevice(axis.DeviceId)}",
        JoystickButtonInputSource button => $"Button {button.ButtonIndex} · {FormatDevice(button.DeviceId)}",
        _ => source.DisplayName
    };

    private string FormatDevice(string id) =>
        latestDevices.FirstOrDefault(device => SourceIdEquals(device.DeviceId, id))?.DisplayName ?? id;

    private async void CaptureBinding_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CaptureTarget target } button || captureCancellation is not null)
        {
            return;
        }

        OverlayProfile startingProfile = profile;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        captureCancellation = cancellation;
        button.SetCurrentValue(ContentControl.ContentProperty, "Listening…");
        InputSourcesGrid.IsEnabled = false;
        ShowBindingStatus(target.Prompt, target.ActionId, "Listening…");

        try
        {
            // Let WPF and Raw Input process the gesture that activated the button before listening.
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background, cancellation.Token);
            InputCaptureResult result = await inputProvider.CaptureNextBindingAsync(target.Kind, target.Device, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(profile, startingProfile))
            {
                return;
            }

            await SaveBindingEditAsync(
                () => target.SourceId is string sourceId
                    ? ProfileEditor.RebindInputSource(profile, sourceId, result.CapturedSource)
                    : ProfileEditor.AddInputBinding(profile, target.ActionId, result.CapturedSource, target.Negative),
                $"Bound {target.ActionName} to {FormatPhysicalBinding(result.CapturedSource)}.",
                target.ActionId);
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(captureCancellation, cancellation))
            {
                ShowBindingStatus($"Capture timed out for {target.ActionName}.", target.ActionId, "Capture timed out");
            }
        }
        catch (Exception exception)
        {
            if (ReferenceEquals(captureCancellation, cancellation))
            {
                log.Error("Binding capture failed.", exception);
                ShowBindingStatus($"Capture failed: {exception.Message}", target.ActionId, "Capture failed");
            }
        }
        finally
        {
            button.GetBindingExpression(ContentControl.ContentProperty)?.UpdateTarget();
            if (ReferenceEquals(captureCancellation, cancellation))
            {
                captureCancellation = null;
                InputSourcesGrid.IsEnabled = true;
            }
        }
    }

    private async void InvertBinding_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: PhysicalBinding binding } checkBox &&
            binding.Capture.SourceId is string id)
        {
            bool invert = checkBox.IsChecked == true;
            await SaveBindingEditAsync(
                () => ProfileEditor.SetJoystickAxisInverted(profile, id, invert),
                invert ? $"Inverted {binding.Label} for {binding.Capture.ActionName}."
                       : $"Restored {binding.Label} for {binding.Capture.ActionName}.");
            checkBox.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
        }
    }

    private async void RemoveBinding_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement
            {
                DataContext: PhysicalBinding { ParentId: string parentId, Capture.SourceId: string id } binding
            })
        {
            await SaveBindingEditAsync(
                () => ProfileEditor.RemoveInputBinding(profile, parentId, id),
                $"Removed {binding.Label} from {binding.Capture.ActionName}.");
        }
    }

    private async void RemoveButtonPair_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BindingRemoval removal })
        {
            await SaveBindingEditAsync(
                () => ProfileEditor.RemoveInputBinding(profile, removal.ParentId, removal.SourceId),
                $"Removed the button pair from {removal.ActionName}.");
        }
    }

    private async Task SaveBindingEditAsync(Func<OverlayProfile> edit, string successMessage, string? actionId = null)
    {
        MainTabs.IsEnabled = false;
        try
        {
            OverlayProfile updated = edit();
            await profileStore.SaveAsync(updated);
            if (isClosing)
            {
                return;
            }

            profile = updated;
            stateEngine.Reset();
            RefreshBindingUi();
            ShowBindingStatus(successMessage, actionId, "Binding saved");
            log.Info(successMessage);
        }
        catch (Exception exception)
        {
            log.Error("Failed to save binding change.", exception);
            ShowBindingStatus($"Could not save binding: {exception.Message}", actionId, "Could not save");
        }
        finally
        {
            MainTabs.IsEnabled = true;
        }
    }

    private void BindingsGrid_OnUnloaded(object sender, RoutedEventArgs e) => CancelActiveCapture();

    private void CancelActiveCapture()
    {
        if (captureCancellation is not { } cancellation)
        {
            return;
        }

        captureCancellation = null;
        cancellation.Cancel();
        InputSourcesGrid.IsEnabled = true;
        if (!isClosing)
        {
            ShowBindingStatus("Capture canceled.", bindingStatusRow?.Id, "Capture canceled");
            FooterStatusText.Text = "Capture canceled.";
        }
    }

    private void ShowBindingStatus(string message, string? actionId = null, string rowMessage = "")
    {
        BindingActionRow? row = actionId is null ? null : bindingRows.FirstOrDefault(item => item.Id == actionId);
        if (bindingStatusRow is not null && !ReferenceEquals(bindingStatusRow, row))
        {
            bindingStatusRow.Status = string.Empty;
        }

        bindingStatusRow = row;
        bindingStatusProfileId = string.IsNullOrEmpty(message) ? null : profile.Id;
        if (row is not null)
        {
            row.Status = rowMessage;
        }

        BindingStatusText.Text = message;
        if (BindingStatusText.IsVisible)
        {
            UIElementAutomationPeer.CreatePeerForElement(BindingStatusText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private sealed record BindingActionRow(string Id, string DisplayName, BindingCell Joystick, BindingCell KeyboardMouse)
        : INotifyPropertyChanged
    {
        private string status = string.Empty;

        public string Status
        {
            get => status;
            set
            {
                if (status != value)
                {
                    status = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed record BindingCell(
        IReadOnlyList<PhysicalBinding> Inputs, IReadOnlyList<CaptureTarget> AddButtons, IReadOnlyList<BindingRemoval> KeyPairs)
    {
        public bool HasSameBindings(BindingCell other) =>
            Inputs.SequenceEqual(other.Inputs) && AddButtons.SequenceEqual(other.AddButtons) && KeyPairs.SequenceEqual(other.KeyPairs);
    }

    private sealed record BindingRemoval(string ParentId, string SourceId, string Label, string ActionName)
    {
        public string Description => $"{Label} from {ActionName}";
    }

    private sealed record PhysicalBinding(CaptureTarget Capture, string? ParentId, bool CanRemove, bool CanInvert, bool IsInverted)
    {
        public string Label => Capture.Label;
        public string RebindLabel => $"Change {Label} for {Capture.ActionName}";
        public string RemoveLabel => $"Remove {Label} from {Capture.ActionName}";
        public string InvertLabel => $"Invert {Label} for {Capture.ActionName}";
    }

    private sealed record CaptureTarget(
        string ActionId, string? SourceId, InputCaptureDevice Device, InputSourceKind? Kind,
        string Label, string ActionName, bool Negative = false)
    {
        public string Prompt => Device == InputCaptureDevice.KeyboardMouse
            ? $"Press a key or mouse button for {ActionName}."
            : Kind switch
            {
                InputSourceKind.Axis => $"Move a joystick axis for {ActionName}.",
                InputSourceKind.Button => $"Press a joystick button for {ActionName}.",
                _ => $"Move a joystick axis or press a joystick button for {ActionName}."
            };
    }
}
