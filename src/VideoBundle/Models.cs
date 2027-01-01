namespace VideoBundle;

public sealed class VideoRow
{
    public string Index { get; set; } = "";
    public string Dfn { get; set; } = "";
    public string Resolution { get; set; } = "";
    public string Codec { get; set; } = "";
    public string Fps { get; set; } = "";
    public string Bandwidth { get; set; } = "";
    public string Size { get; set; } = "";
}

public sealed class AudioRow
{
    public string Index { get; set; } = "";
    public string Codec { get; set; } = "";
    public string Bandwidth { get; set; } = "";
    public string Size { get; set; } = "";
}

public sealed class PageRow
{
    public int Index { get; set; }
    public string Aid { get; set; } = "";
    public string Title { get; set; } = "";
    public string Duration { get; set; } = "";
}
