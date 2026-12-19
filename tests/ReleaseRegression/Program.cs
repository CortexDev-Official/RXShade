using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using RXShade.Capture;
using RXShade.Graphics;
using RXShade.Models;
using RXShade.ViewModels;
using RXShade.Views;

namespace ReleaseRegression;

internal static class Program
{
    private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly PropertyInfo[] EditableSettings = typeof(FilterSettings)
        .GetProperties(BindingFlags.Instance | BindingFlags.Public)
        .Where(p => p.CanRead && p.CanWrite &&
            (p.PropertyType == typeof(bool) || p.PropertyType == typeof(double)))
        .OrderBy(p => p.Name, StringComparer.Ordinal)
        .ToArray();
    private static int _passed;
    private static int _failed;

    [STAThread]
    private static int Main()
    {
        Console.WriteLine("Release regressions: production setters/events, no capture or windows.");
        Run("Off after manual edits resets all filter defaults", ResetFromManualEdits);

        foreach (FilterPreset preset in Enum.GetValues<FilterPreset>())
        {
            var selected = preset;
            Run($"{selected} selection notifies current passthrough state", () => PresetNotification(selected));
        }

        foreach (PropertyInfo property in EditableSettings)
        {
            var edited = property;
            Run($"Manual {edited.Name} edit clears preset", () => ManualEdit(edited));
        }

        Run("Repeated Off resets are idempotent", RepeatedReset);
        Run("Repeated Stop preserves suppression", () => OverlayStop(true));
        Run("Repeated Stop preserves unsuppressed state", () => OverlayStop(false));
        Console.WriteLine($"TOTAL: {_passed} PASS, {_failed} FAIL");
        return _failed == 0 ? 0 : 1;
    }

    private static MainViewModel NewViewModel()
    {
        var engine = (RenderEngine)RuntimeHelpers.GetUninitializedObject(typeof(RenderEngine));
        SetField(engine, "<Settings>k__BackingField", new FilterSettings());
        var model = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        SetField(model, "<Engine>k__BackingField", engine);
        MethodInfo onSettingsChanged = typeof(MainViewModel).GetMethod("OnSettingsChanged", InstanceFields)
            ?? throw new MissingMethodException(nameof(MainViewModel), "OnSettingsChanged");
        model.Settings.Changed += (Action)onSettingsChanged.CreateDelegate(typeof(Action), model);
        Require(!model.IsRunning, "Fixture must not start capture.");
        return model;
    }

    private static void ResetFromManualEdits()
    {
        MainViewModel model = NewViewModel();
        var defaults = new FilterSettings();
        foreach (PropertyInfo property in EditableSettings)
            ChangeValue(model.Settings, property);

        Require(model.ActivePreset == FilterPreset.Off, "Manual edits should leave Off selected.");
        Require(model.Settings.AnyEnabled, "Fixture must enable filters before reset.");
        model.ActivePreset = FilterPreset.Off;
        AssertDefaults(model, defaults);
    }

    private static void PresetNotification(FilterPreset preset)
    {
        MainViewModel model = NewViewModel();
        if (preset == FilterPreset.Off)
            model.Settings.BloomEnabled = true;

        var notifications = new List<bool>();
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.IsPassthrough))
                notifications.Add(model.IsPassthrough);
        };

        model.ActivePreset = preset;
        bool expectedPassthrough = preset == FilterPreset.Off;
        Require(model.ActivePreset == preset, "Applying a preset must not clear its selected chip.");
        Require(model.IsPassthrough == expectedPassthrough, "Unexpected final passthrough value.");
        Require(notifications.Count == 1, $"Expected one passthrough notification, got {notifications.Count}.");
        Require(notifications[0] == expectedPassthrough, "Notification exposed stale passthrough state.");
    }

    private static void ManualEdit(PropertyInfo property)
    {
        MainViewModel model = NewViewModel();
        model.ActivePreset = FilterPreset.Vivid;
        Require(model.ActivePreset == FilterPreset.Vivid, "Fixture preset was not applied.");
        int presetNotifications = 0;
        int passthroughNotifications = 0;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.ActivePreset)) presetNotifications++;
            if (args.PropertyName == nameof(MainViewModel.IsPassthrough)) passthroughNotifications++;
        };

        ChangeValue(model.Settings, property);
        Require(model.ActivePreset == FilterPreset.Off, "A manual edit left the preset selected.");
        Require(presetNotifications == 1, "Manual edit must notify the cleared preset chip once.");
        Require(passthroughNotifications == 1, "Manual edit must notify passthrough once.");
        Require(model.IsPassthrough == !model.Settings.AnyEnabled, "Manual edit left incorrect passthrough state.");
    }

    private static void RepeatedReset()
    {
        MainViewModel model = NewViewModel();
        model.ActivePreset = FilterPreset.HDR;
        var defaults = new FilterSettings();
        for (int i = 0; i < 5; i++)
        {
            model.ActivePreset = FilterPreset.Off;
            AssertDefaults(model, defaults);
        }
    }

    private static void OverlayStop(bool suppressed)
    {
        var overlay = (OverlayController)RuntimeHelpers.GetUninitializedObject(typeof(OverlayController));
        var tracker = new DispatcherTimer();
        SetField(overlay, "_tracker", tracker);
        SetField(overlay, "_outputId", -1);
        SetField(overlay, "_suppress", suppressed);
        SetField(overlay, "_visible", true);
        SetField(overlay, "_target", new CaptureTarget { Handle = IntPtr.Zero, Title = "Regression fixture" });
        Require(!overlay.IsActive, "Fixture must not own a real window.");

        for (int i = 0; i < 3; i++)
        {
            overlay.Stop();
            Require((bool)GetField(overlay, "_suppress")! == suppressed, "Stop changed desired suppression.");
            Require(!overlay.IsActive, "Stop left an active overlay.");
            Require(GetField(overlay, "_window") is null, "Stop left a window reference.");
            Require(GetField(overlay, "_target") is null, "Stop left a capture target.");
            Require(!(bool)GetField(overlay, "_visible")!, "Stop left visible state set.");
            Require((int)GetField(overlay, "_outputId")! == -1, "Stop left an output ID.");
            Require(!tracker.IsEnabled, "Stop left the tracking timer enabled.");
        }
    }

    private static void ChangeValue(FilterSettings settings, PropertyInfo property)
    {
        object current = property.GetValue(settings)!;
        object changed = property.PropertyType == typeof(bool)
            ? (object)!(bool)current
            : (double)current < 100 ? (double)current + 1 : (double)current - 1;
        property.SetValue(settings, changed);
    }

    private static void AssertDefaults(MainViewModel model, FilterSettings defaults)
    {
        foreach (PropertyInfo property in EditableSettings)
            Require(Equals(property.GetValue(model.Settings), property.GetValue(defaults)),
                $"{property.Name} was not restored to its default.");
        Require(model.ActivePreset == FilterPreset.Off, "Reset left a preset selected.");
        Require(model.IsPassthrough && !model.Settings.AnyEnabled, "Reset left a filter enabled.");
    }

    private static FieldInfo FindField(object instance, string name) =>
        instance.GetType().GetField(name, InstanceFields)
        ?? throw new MissingFieldException(instance.GetType().FullName, name);

    private static void SetField(object instance, string name, object value) =>
        FindField(instance, name).SetValue(instance, value);

    private static object? GetField(object instance, string name) => FindField(instance, name).GetValue(instance);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"PASS: {name}");
        }
        catch (Exception exception)
        {
            _failed++;
            Console.WriteLine($"FAIL: {name}: {exception.GetBaseException().Message}");
        }
    }
}
