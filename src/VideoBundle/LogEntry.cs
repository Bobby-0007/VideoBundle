using System.ComponentModel;
using System.Windows;

namespace VideoBundle;

/// <summary>One line shown in the per-line log panel. Percent lines carry their own small progress bar.</summary>
public sealed class LogEntry : INotifyPropertyChanged
{
    private string _text = "";
    private double _progress;
    private bool _hasBar;

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        }
    }

    public double Progress
    {
        get => _progress;
        set
        {
            if (Math.Abs(_progress - value) < 0.01) return;
            _progress = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Progress)));
        }
    }

    public bool HasBar
    {
        get => _hasBar;
        set
        {
            if (_hasBar == value) return;
            _hasBar = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BarVisibility)));
        }
    }

    public Visibility BarVisibility => _hasBar ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Normalized text before a percent value; consecutive lines with the same key update one row.</summary>
    public string ProgressKey { get; set; } = "";

    public event PropertyChangedEventHandler? PropertyChanged;
}
