using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Models;

namespace Subline.ViewModels;

public abstract partial class ParamFieldViewModel : ObservableObject
{
    protected ParamFieldViewModel(MainViewModel owner, string key, string label, bool isOverridden)
    {
        Owner = owner;
        Key = key;
        Label = label;
        _isOverridden = isOverridden;
    }

    protected MainViewModel Owner { get; }

    public string Key { get; }
    public string Label { get; }

    [ObservableProperty]
    private bool _isOverridden;
}

public sealed partial class SelectFieldViewModel : ParamFieldViewModel
{
    [ObservableProperty]
    private string _selectedOption;

    public SelectFieldViewModel(MainViewModel owner, string key, string label, bool isOverridden,
        IReadOnlyList<string> options, string value)
        : base(owner, key, label, isOverridden)
    {
        Options = options;
        _selectedOption = value;
    }

    public IReadOnlyList<string> Options { get; }

    partial void OnSelectedOptionChanged(string value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            Owner.ApplyParam(Key, value);
        }
    }
}

public sealed partial class RangeFieldViewModel : ParamFieldViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Display))]
    private double _value;

    public RangeFieldViewModel(MainViewModel owner, string key, string label, bool isOverridden,
        double minimum, double maximum, double value)
        : base(owner, key, label, isOverridden)
    {
        Minimum = minimum;
        Maximum = maximum;
        _value = value;
    }

    public double Minimum { get; }
    public double Maximum { get; }

    public string Display => $"{Value / 100d:0.00}×";

    partial void OnValueChanged(double value)
        => Owner.ApplyParam(Key, Math.Round(value).ToString(CultureInfo.InvariantCulture));
}

public sealed partial class SegmentViewModel : ObservableObject
{
    private readonly SegmentsFieldViewModel _field;

    [ObservableProperty]
    private string _start;

    [ObservableProperty]
    private string _end;

    public SegmentViewModel(SegmentsFieldViewModel field, string start, string end)
    {
        _field = field;
        _start = start;
        _end = end;
    }

    partial void OnStartChanged(string value) => _field.Push();

    partial void OnEndChanged(string value) => _field.Push();

    [RelayCommand]
    private void Delete() => _field.Delete(this);
}

public sealed partial class SegmentsFieldViewModel : ParamFieldViewModel
{
    public SegmentsFieldViewModel(MainViewModel owner, string key, string label, bool isOverridden,
        IEnumerable<SegmentRange> segments)
        : base(owner, key, label, isOverridden)
    {
        foreach (var segment in segments)
        {
            Segments.Add(new SegmentViewModel(this, segment.Start, segment.End));
        }
    }

    public ObservableCollection<SegmentViewModel> Segments { get; } = new();

    public bool IsEmpty => Segments.Count == 0;

    [RelayCommand]
    private void AddSegment()
    {
        Segments.Add(new SegmentViewModel(this, "00:00:00", "00:00:30"));
        OnPropertyChanged(nameof(IsEmpty));
        Push();
    }

    public void Delete(SegmentViewModel segment)
    {
        Segments.Remove(segment);
        OnPropertyChanged(nameof(IsEmpty));
        Push();
    }

    public void Push()
    {
        var items = Segments.Select(s => new SegmentRange(s.Start, s.End)).ToList();
        Owner.ApplySegments(Key, items);
    }
}

public sealed partial class ParamSectionViewModel : ObservableObject
{
    private readonly MainViewModel _owner;

    [ObservableProperty]
    private bool _isEnabled;

    public ParamSectionViewModel(MainViewModel owner, ParamSectionDef definition, bool isEnabled)
    {
        _owner = owner;
        OpKey = definition.OpKey;
        Label = definition.Label;
        _isEnabled = isEnabled;
        Fields = new ObservableCollection<ParamFieldViewModel>();
    }

    public string OpKey { get; }
    public string Label { get; }
    public ObservableCollection<ParamFieldViewModel> Fields { get; }

    public bool IsOff => !IsEnabled;
    public double FieldsOpacity => IsEnabled ? 1 : 0.32;
    public string StateText => IsEnabled ? "启用" : "关闭";

    partial void OnIsEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(IsOff));
        OnPropertyChanged(nameof(FieldsOpacity));
        OnPropertyChanged(nameof(StateText));
        _owner.ApplyOp(OpKey, value);
    }
}