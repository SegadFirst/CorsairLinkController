namespace CorsairLink.Controller;

/// <summary>Starting designs written to lcd-layouts the first time; the user duplicates and edits them.</summary>
public static class LcdTemplates
{
    private const string Cyan = "#38e1ff";
    private const string Violet = "#8b5cff";
    private const string Pink = "#ff4fd8";
    private const string Red = "#ff5468";
    private const string Text = "#e9ecf5";
    private const string Muted = "#8a90a6";

    public static IEnumerable<LcdLayout> All() => [Liquid(), DualArc(), Panel(), Minimal()];

    private static LcdBackground AppBackground() => new()
    {
        Type = "solid",
        Colors = ["#07080d"],
        Halos =
        [
            new() { X = 120, Y = 90, Radius = 260, Color = Violet, Intensity = 0.35f },
            new() { X = 380, Y = 400, Radius = 240, Color = Cyan, Intensity = 0.14f },
        ],
    };

    /// <summary>The design shown so far: liquid big in Geist Black, gradient gauge, CPU/GPU chips.</summary>
    public static LcdLayout Liquid() => new()
    {
        Name = "Líquido",
        Background = AppBackground(),
        Layers =
        [
            new() { Type = "arc", Name = "Anillo", Sensor = "liquid", Min = 25, Max = 45, Radius = 200, Thickness = 24, Start = 135, Sweep = 270,
                Paint = new() { Mode = "gradient", Colors = [Cyan, Violet, Pink, Red] }, Glow = 14, GlowIntensity = 0.3f },
            new() { Type = "card", Name = "Píldora", Y = 121, Width = 118, Height = 34, Corner = 17, Paint = new() { Colors = ["#ffffff22"] }, Border = 0, BeastColor = null, Show = "normal" },
            new() { Type = "card", Name = "Píldora bestia", Y = 121, Width = 168, Height = 34, Corner = 17, Paint = new() { Colors = ["#ff546855"] }, Border = 0, BeastColor = null, Show = "beast" },
            new() { Type = "text", Name = "Etiqueta", Text = "LÍQUIDO", Y = 121, Size = 18, Weight = 600, LetterSpacing = 1, Paint = new() { Colors = [Muted] }, BeastColor = null, Show = "normal" },
            new() { Type = "text", Name = "Etiqueta bestia", Text = "MODO BESTIA", Y = 121, Size = 18, Weight = 600, LetterSpacing = 1, Paint = new() { Colors = ["#ffbec8"] }, BeastColor = null, Show = "beast" },
            new() { Type = "value", Name = "Temperatura", Sensor = "liquid", Decimals = 1, X = 344, Y = 222, Align = "right", Size = 116, Weight = 900, Paint = new() { Colors = [Text] }, BeastColor = null },
            new() { Type = "text", Name = "Unidad", Text = "°C", X = 350, Y = 188, Align = "left", Size = 28, Weight = 900, Paint = new() { Colors = [Cyan] } },
            new() { Type = "card", Name = "Tarjeta CPU", X = 170, Y = 325, Width = 132, Height = 58, Corner = 16, Paint = new() { Colors = ["#ffffff12"] }, BeastColor = null },
            new() { Type = "text", Name = "CPU", Text = "CPU", X = 114, Y = 316, Align = "left", Size = 14, Weight = 600, Paint = new() { Colors = [Muted] }, BeastColor = null },
            new() { Type = "value", Name = "CPU valor", Sensor = "cpu", Unit = "°", X = 152, Y = 316, Align = "left", Size = 26, Weight = 900, Paint = new() { Colors = [Text] }, BeastColor = null },
            new() { Type = "arc", Name = "Barra CPU", Sensor = "cpu", Min = 30, Max = 95, X = 170, Y = 1340, Radius = 1000, Thickness = 5, Start = -93.1f, Sweep = 6.2f,
                Paint = new() { Mode = "gradient", Colors = [Cyan, Pink, Red] }, TrackOpacity = 0.12f },
            new() { Type = "card", Name = "Tarjeta GPU", X = 310, Y = 325, Width = 132, Height = 58, Corner = 16, Paint = new() { Colors = ["#ffffff12"] }, BeastColor = null },
            new() { Type = "text", Name = "GPU", Text = "GPU", X = 254, Y = 316, Align = "left", Size = 14, Weight = 600, Paint = new() { Colors = [Muted] }, BeastColor = null },
            new() { Type = "value", Name = "GPU valor", Sensor = "gpu", Unit = "°", X = 292, Y = 316, Align = "left", Size = 26, Weight = 900, Paint = new() { Colors = [Text] }, BeastColor = null },
            new() { Type = "arc", Name = "Barra GPU", Sensor = "gpu", Min = 30, Max = 85, X = 310, Y = 1340, Radius = 1000, Thickness = 5, Start = -93.1f, Sweep = 6.2f,
                Paint = new() { Mode = "gradient", Colors = [Cyan, Pink, Red] }, TrackOpacity = 0.12f },
            new() { Type = "text", Name = "Aviso", Text = "{alert}", Y = 392, Size = 17, Weight = 600, Paint = new() { Colors = ["#ffa0ac"] }, BeastColor = null, Show = "beast" },
        ],
    };

    /// <summary>CPU on the left half, GPU on the right, both gauges to the edge.</summary>
    public static LcdLayout DualArc() => new()
    {
        Name = "Doble arco",
        Background = new() { Type = "radial", Colors = ["#141a33", "#07080d"], Halos = [new() { X = 240, Y = 240, Radius = 180, Color = Violet, Intensity = 0.18f }] },
        Layers =
        [
            new() { Type = "arc", Name = "Arco CPU", Sensor = "cpu", Min = 30, Max = 95, Radius = 0, Thickness = 20, Start = 100, Sweep = 160, RoundCaps = false,
                Paint = new() { Mode = "gradient", Colors = [Cyan, Violet, Red] }, Glow = 10, GlowIntensity = 0.25f, Segments = 16 },
            new() { Type = "arc", Name = "Arco GPU", Sensor = "gpu", Min = 30, Max = 85, Radius = 0, Thickness = 20, Start = 80, Sweep = -160, RoundCaps = false,
                Paint = new() { Mode = "gradient", Colors = ["#3dffb0", Cyan, Pink] }, Glow = 10, GlowIntensity = 0.25f, Segments = 16 },
            new() { Type = "text", Name = "CPU", Text = "CPU", X = 152, Y = 176, Size = 20, Weight = 700, LetterSpacing = 2, Paint = new() { Colors = [Muted] }, BeastColor = null },
            new() { Type = "value", Name = "CPU valor", Sensor = "cpu", Unit = "°", X = 152, Y = 236, Size = 72, Weight = 900, Paint = new() { Colors = [Text] } },
            new() { Type = "text", Name = "GPU", Text = "GPU", X = 328, Y = 176, Size = 20, Weight = 700, LetterSpacing = 2, Paint = new() { Colors = [Muted] }, BeastColor = null },
            new() { Type = "value", Name = "GPU valor", Sensor = "gpu", Unit = "°", X = 328, Y = 236, Size = 72, Weight = 900, Paint = new() { Colors = [Text] } },
            new() { Type = "card", Name = "Separador", Y = 230, Width = 2, Height = 120, Corner = 1, Paint = new() { Colors = ["#ffffff20"] }, Border = 0, BeastColor = null },
            new() { Type = "value", Name = "Líquido", Sensor = "liquid", Decimals = 1, Prefix = "Líquido  ", Unit = " °C", Y = 330, Size = 24, Weight = 600, Paint = new() { Colors = [Cyan] } },
            new() { Type = "text", Name = "Hora", Text = "{time}", Y = 376, Size = 20, Weight = 500, Paint = new() { Colors = [Muted] }, BeastColor = null },
        ],
    };

    /// <summary>Everything at once: liquid, CPU, GPU, time.</summary>
    public static LcdLayout Panel() => new()
    {
        Name = "Panel",
        Background = new() { Type = "linear", Angle = 60, Colors = ["#10132a", "#07080d", "#071a1f"] },
        Layers =
        [
            new() { Type = "arc", Name = "Borde", Sensor = "liquid", Min = 25, Max = 45, Radius = 0, Thickness = 8, Start = -90, Sweep = 360, RoundCaps = false,
                Paint = new() { Mode = "gradient", Colors = [Cyan, Violet, Pink, Red] }, Glow = 10, GlowIntensity = 0.35f, Ticks = 0 },
            new() { Type = "text", Name = "Hora", Text = "{time}", Y = 96, Size = 30, Weight = 300, Paint = new() { Colors = [Text] }, BeastColor = null },
            new() { Type = "text", Name = "Etiqueta", Text = "LÍQUIDO", Y = 150, Size = 16, Weight = 600, LetterSpacing = 3, Paint = new() { Colors = [Muted] }, BeastColor = null },
            new() { Type = "value", Name = "Líquido", Sensor = "liquid", Decimals = 1, Unit = "°", Y = 210, Size = 96, Weight = 900,
                Paint = new() { Mode = "gradient", Angle = 90, Colors = ["#ffffff", "#b9c4ff"] } },
            new() { Type = "card", Name = "Tarjeta CPU", X = 165, Y = 318, Width = 140, Height = 84, Corner = 20, Paint = new() { Colors = ["#ffffff10"] }, BeastColor = null },
            new() { Type = "text", Name = "CPU", Text = "CPU", X = 165, Y = 294, Size = 14, Weight = 600, LetterSpacing = 2, Paint = new() { Colors = [Muted] }, BeastColor = null },
            new() { Type = "value", Name = "CPU valor", Sensor = "cpu", Unit = "°", X = 165, Y = 330, Size = 40, Weight = 800, Min = 30, Max = 95,
                Paint = new() { Mode = "value", Colors = [Cyan, "#ffb547", Red] } },
            new() { Type = "card", Name = "Tarjeta GPU", X = 315, Y = 318, Width = 140, Height = 84, Corner = 20, Paint = new() { Colors = ["#ffffff10"] }, BeastColor = null },
            new() { Type = "text", Name = "GPU", Text = "GPU", X = 315, Y = 294, Size = 14, Weight = 600, LetterSpacing = 2, Paint = new() { Colors = [Muted] }, BeastColor = null },
            new() { Type = "value", Name = "GPU valor", Sensor = "gpu", Unit = "°", X = 315, Y = 330, Size = 40, Weight = 800, Min = 30, Max = 85,
                Paint = new() { Mode = "value", Colors = [Cyan, "#ffb547", Red] } },
            new() { Type = "text", Name = "Aviso", Text = "⚡ {alert}", Y = 392, Size = 16, Weight = 600, Paint = new() { Colors = [Red] }, Show = "beast" },
        ],
    };

    /// <summary>Only the number and a thin ring.</summary>
    public static LcdLayout Minimal() => new()
    {
        Name = "Minimalista",
        Background = new() { Type = "solid", Colors = ["#000000"] },
        Layers =
        [
            new() { Type = "arc", Name = "Anillo", Sensor = "liquid", Min = 25, Max = 45, Radius = 222, Thickness = 4, Start = -90, Sweep = 360, RoundCaps = true,
                Paint = new() { Mode = "value", Colors = [Cyan, Violet, Red] }, TrackOpacity = 0.08f, Glow = 6, GlowIntensity = 0.5f },
            new() { Type = "value", Name = "Líquido", Sensor = "liquid", Unit = "°", X = 252, Y = 240, Size = 170, Weight = 200, Paint = new() { Colors = ["#ffffff"] } },
        ],
    };
}
