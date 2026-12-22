using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ZeroToolbox.IssuerPanel.ViewModels;

public enum ActivityTone
{
    Idle,
    Active,
    Done,
    Error,
}

public sealed class ActivityItem : INotifyPropertyChanged
{
    private ActivityTone _tone;
    private string _text;
    private string _time;

    public ActivityItem(string time, string text, ActivityTone tone)
    {
        _time = time;
        _text = text;
        _tone = tone;
    }

    public string Time
    {
        get => _time;
        set { _time = value; OnPropertyChanged(); }
    }

    public string Text
    {
        get => _text;
        set { _text = value; OnPropertyChanged(); }
    }

    public ActivityTone Tone
    {
        get => _tone;
        set { _tone = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
