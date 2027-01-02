using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;

namespace Park.App.Controls;

/// <summary>
/// Tracks logical visibility activation for keep-alive pages mounted in persistent stage grids.
/// Keeps cached sections warm in the visual tree while allowing views to pause background UI
/// timers when hidden and check lightweight version counters upon becoming visible again.
/// </summary>
internal static class SectionLifecycle
{
    private sealed class State
    {
        public bool Managed;
        public bool IsActive = true;
        public List<Action>? Activated;
        public List<Action>? Deactivated;
    }

    private static readonly ConditionalWeakTable<FrameworkElement, State> States = new();

    public static bool IsActive(FrameworkElement element) =>
        !States.TryGetValue(element, out var state) || state.IsActive;

    public static void OnActivated(FrameworkElement element, Action handler)
    {
        var state = States.GetOrCreateValue(element);
        (state.Activated ??= []).Add(handler);
    }

    public static void OnDeactivated(FrameworkElement element, Action handler)
    {
        var state = States.GetOrCreateValue(element);
        (state.Deactivated ??= []).Add(handler);
    }

    public static void SetActive(FrameworkElement? element, bool active)
    {
        if (element is null) return;
        var state = States.GetOrCreateValue(element);
        if (state.Managed && state.IsActive == active) return;
        state.Managed = true;
        state.IsActive = active;
        var handlers = active ? state.Activated : state.Deactivated;
        if (handlers is null) return;
        foreach (var handler in handlers.ToArray())
            handler();
    }
}
