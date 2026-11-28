using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

public sealed partial class EditorViewModel
{
    // ---------------------------------------------------------------- a key chosen on the timeline

    /// <summary>The chosen item's moment whose diamond was pressed (seconds after the item's start).</summary>
    (Guid Item, double At)? _key;

    /// <summary>
    /// The key chosen on the timeline: its item, the first value keyed at that moment (several values keyed at one moment are
    /// one diamond, chosen, moved and removed together) and the moment. Null once the item is no longer the chosen one or
    /// the key is gone.
    /// </summary>
    public (Guid Item, KeyProp Prop, double At)? SelectedKey =>
        _key is { } chosen && Posed is { } item && item.Id == chosen.Item && item.Keys.FirstOrDefault(k => Math.Abs(k.At - chosen.At) <= PoseKey.Near) is { } key
            ? (item.Id, key.Prop, key.At)
            : null;

    /// <summary>A diamond pressed on the chosen bar: that moment's keys are the chosen ones and the playhead goes there.</summary>
    public void ChooseKey(double at)
    {
        if (Posed is not { } item || !item.Keys.Any(k => Math.Abs(k.At - at) <= PoseKey.Near))
            return;
        _key = (item.Id, at);
        BeginSeek();
        PlayheadOutput = Project.ToOutput(item.Start + at);
        EndSeek();
        Raise(nameof(SelectedKey));
    }

    /// <summary>A press anywhere else: no key is chosen.</summary>
    public void ClearKey()
    {
        if (_key == null)
            return;
        _key = null;
        Raise(nameof(SelectedKey));
    }

    /// <summary>
    /// A diamond dragged: the keys the item had at <paramref name="from"/> when it was pressed, at <paramref name="to"/>
    /// instead (inside the item's time). Repeated ones are one step to undo.
    /// </summary>
    public void MoveKey(EditItem pressed, double from, double to)
    {
        var keys = pressed.Keys.Where(k => Math.Abs(k.At - from) <= PoseKey.Near).ToList();
        if (keys.Count == 0)
            return;
        to = Math.Clamp(to, 0, Math.Max(0, pressed.End - pressed.Start));
        var next = pressed with { Keys = [.. pressed.Keys.Where(k => !keys.Contains(k))] };
        foreach (var key in keys)
            next = next.WithKey(key with { At = to });
        _key = (pressed.Id, to);
        Amend("key:" + pressed.Id, Project.With(next));
        Raise(nameof(SelectedKey));
    }

    /// <summary>Delete with a key chosen: that moment's keys go, the item stays. False: no key is chosen.</summary>
    bool DeleteKey()
    {
        if (SelectedKey is not { } chosen || Posed is not { } item)
            return false;
        var next = item;
        foreach (var key in item.Keys.Where(k => Math.Abs(k.At - chosen.At) <= PoseKey.Near).ToList())
            next = WithoutKeyKept(next, key);
        _key = null;
        Apply(Project.With(next));
        Raise(nameof(SelectedKey));
        return true;
    }

    /// <summary>The item without that key; when it was its value's last key the item keeps the key's value as its own, so nothing jumps.</summary>
    static EditItem WithoutKeyKept(EditItem item, PoseKey key)
    {
        var next = item.WithoutKey(key.Prop, key.At);
        return next.Keys.All(k => k.Prop != key.Prop) ? EditGeometry.WithPose(next, key.Prop, key.A, key.B, item.Start + key.At) : next;
    }
}
