using Kairos.Engine.Edit;

namespace Kairos.Ui.Edit;

/// <summary>
/// Advanced, the chosen pictures and videos over the picture: a colour removed from them (a green screen) and their mask;
/// and for everything drawn on the picture, how it mixes with what is under it.
/// </summary>
public sealed partial class EditorViewModel
{
    /// <summary>The colours a screen behind someone usually has: the row's dots (any other comes from the picker or the picture).</summary>
    static readonly string[] Screens = ["#00FF00", "#0000FF"];

    /// <summary>The first chosen picture's or video's: what the two sections show (a change goes to every chosen one).</summary>
    (ColourKey? Key, MaskKind Mask, double Feather) LayerNow =>
        SelectedItems.FirstOrDefault(i => i is ImageItem or VideoItem) is { } first ? LayerLook.Of(first) : default;

    /// <param name="step">A switch, a tile or a pick: a step of its own to undo (a slider's moves are one).</param>
    void SetLayers(string what, Func<ColourKey?, MaskKind, double, (ColourKey?, MaskKind, double)> change, bool step = false)
    {
        Restyle<EditItem>(what, item =>
        {
            var (key, mask, feather) = LayerLook.Of(item);
            (key, mask, feather) = change(key, mask, feather);
            return LayerLook.With(item, key, mask, feather);
        });
        if (step)
            EndAmend();
        RaiseLayers();
    }

    void SetChroma(string what, Func<ColourKey, ColourKey> change, bool step = false) =>
        SetLayers(what, (key, mask, feather) => (key == null ? null : change(key), mask, feather), step);

    /// <summary>A colour is removed from the chosen one (switched on: green, a screen's usual colour).</summary>
    public bool ChromaOn
    {
        get => LayerNow.Key != null;
        set
        {
            if (value != ChromaOn)
                SetLayers("chroma", (key, mask, feather) => (value ? key ?? new ColourKey(Screens[0]) : null, mask, feather), step: true);
        }
    }

    /// <summary>The colour removed, "#RRGGBB".</summary>
    public string ChromaColour
    {
        get => LayerNow.Key?.ColorHex ?? "";
        set
        {
            if (ColourMath.TryParse(value, out string hex) && hex != ChromaColour)
                SetChroma("chroma-colour", key => key with { ColorHex = hex });
        }
    }

    IReadOnlyList<SwatchChoice>? _chromaSwatches;

    public IReadOnlyList<SwatchChoice> ChromaSwatches => _chromaSwatches ??= Swatches(hex => ChromaColour = hex, ChromaColour, Screens);

    public double ChromaTolerance
    {
        get => LayerNow.Key?.Tolerance ?? 0;
        set => SetChroma("chroma-tolerance", key => key with { Tolerance = Math.Clamp(value, 0, 1) });
    }

    public double ChromaSoftness
    {
        get => LayerNow.Key?.Softness ?? 0;
        set => SetChroma("chroma-softness", key => key with { Softness = Math.Clamp(value, 0, 1) });
    }

    public string ChromaToleranceLabel => Percent(ChromaTolerance);

    public string ChromaSoftnessLabel => Percent(ChromaSoftness);

    bool _picksChroma;

    /// <summary>
    /// The next press on the preview takes the colour of the chosen one's own picture there (<see cref="PickChroma"/>): only
    /// in Advanced (its button is there) and while a colour is removed from what is chosen. Choosing something else, or Esc, ends it.
    /// </summary>
    public bool PicksChroma
    {
        get => _picksChroma && IsAdvanced && ChromaOn;
        set
        {
            _picksChroma = value;
            Raise();
        }
    }

    /// <summary>
    /// A press on the preview while <see cref="PicksChroma"/>, at a point of the picture (0..1) on a preview that big: the
    /// colour there of the chosen one's own picture becomes the colour removed, and the picking ends. Off its picture: nothing.
    /// </summary>
    public void PickChroma(System.Windows.Point at, System.Windows.Size preview)
    {
        double source = Project.ToSource(PlayheadOutput) ?? 0;
        if (SelectedItems.Where(i => LayerLook.Of(i).Key != null).Select(i => ItemRenderer.ColourAt(i, preview, at, source)).FirstOrDefault(c => c != null) is not { } colour)
            return;
        string hex = $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}";
        _picksChroma = false;
        SetChroma("chroma-pick", key => key with { ColorHex = hex }, step: true);
    }

    public MaskKind LayerMask
    {
        get => LayerNow.Mask;
        set
        {
            if (value != LayerMask)
                SetLayers("mask", (key, _, feather) => (key, value, feather), step: true);
        }
    }

    /// <summary>The chosen one has a mask: its feather shows.</summary>
    public bool HasLayerMask => LayerMask != MaskKind.None;

    public double LayerFeather
    {
        get => LayerNow.Feather;
        set => SetLayers("mask-feather", (key, mask, _) => (key, mask, value));
    }

    public string LayerFeatherLabel => Percent(LayerFeather);

    /// <summary>The first chosen thing drawn on the picture: its blend is what the section shows (a change goes to every chosen one).</summary>
    EditItem? Blendable => SelectedItems.FirstOrDefault(EditCanvas.Poses);

    public Blend ItemBlend
    {
        get => Blendable?.Blend ?? Blend.Normal;
        set
        {
            if (value == ItemBlend)
                return;
            Restyle<EditItem>("blend", item => EditCanvas.Poses(item) ? item with { Blend = value } : item);
            EndAmend();
            RaiseLayers();
        }
    }

    bool _cardMixes;

    /// <summary>The preview's picture is drawn on the graphics card, which mixes blended items into it (the page says so; without one they show as Normal).</summary>
    public bool CardMixes
    {
        get => _cardMixes;
        set
        {
            if (value == _cardMixes)
                return;
            _cardMixes = value;
            Raise();
            Raise(nameof(ShowsBlendNote));
            BlendedMoved?.Invoke();
        }
    }

    /// <summary>The items the card draws into the picture now (the blended ones and what lies under them), as they are held while dragged (the canvas's <see cref="EditCanvas.ForCard"/>).</summary>
    internal Func<IReadOnlyList<EditItem>>? BlendedNow { get; set; }

    /// <summary>What the card mixes in moved or changed without the edit changing (a drag on the canvas): the card draws its picture again.</summary>
    internal event Action? BlendedMoved;

    internal void TellBlendedMoved() => BlendedMoved?.Invoke();

    /// <summary>
    /// The chosen one's blend does not show in the preview now: no card draws it, the edit is a 9:16 frame (put together by
    /// the page), or it and what lies under it are more than the card takes (<see cref="EditCanvas.OnCard"/>). Its section
    /// says the preview shows it as Normal.
    /// </summary>
    public bool ShowsBlendNote => Blendable is { Blend: not Blend.Normal } first && (!CardMixes || Project.Frame != null || NotOnCard(first));

    bool NotOnCard(EditItem item)
    {
        double source = Project.ToSource(PlayheadOutput) ?? 0;
        return EditCanvas.Showing(Project, source).Any(i => i.Id == item.Id) && EditCanvas.OnCard(Project, source).All(i => i.Id != item.Id);
    }

    void RaiseLayers()
    {
        foreach (string name in new[] { nameof(ChromaOn), nameof(ChromaColour), nameof(ChromaTolerance), nameof(ChromaSoftness), nameof(ChromaToleranceLabel),
                     nameof(ChromaSoftnessLabel), nameof(PicksChroma), nameof(LayerMask), nameof(HasLayerMask), nameof(LayerFeather), nameof(LayerFeatherLabel),
                     nameof(ItemBlend), nameof(ShowsBlendNote) })
            Raise(name);
        foreach (var swatch in _chromaSwatches ?? [])
            swatch.Refresh(ChromaColour);
    }
}
