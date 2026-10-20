using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Core;

namespace Subline.ViewModels;

public sealed class ParamOptionViewModel
{
    public ParamOptionViewModel(string value, string display)
    {
        Value = value;
        Display = display;
    }

    public string Value { get; }
    public string Display { get; }
}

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
    private bool _syncing;

    [ObservableProperty]
    private ParamOptionViewModel? _selectedOption;

    public SelectFieldViewModel(MainViewModel owner, string key, string label, bool isOverridden,
        IReadOnlyList<ParamOption> options, string value)
        : base(owner, key, label, isOverridden)
    {
        Options = options
            .Select(option => new ParamOptionViewModel(option.Value, owner.Localize(option.LabelKey)))
            .ToList();

        _selectedOption = Options.FirstOrDefault(option => option.Value == value) ?? Options.FirstOrDefault();
    }

    public IReadOnlyList<ParamOptionViewModel> Options { get; }

    partial void OnSelectedOptionChanged(ParamOptionViewModel? value)
    {
        if (_syncing || value is null || string.IsNullOrEmpty(value.Value))
        {
            return;
        }

        _syncing = true;
        try
        {
            Owner.ApplyParam(Key, value.Value);
        }
        finally
        {
            _syncing = false;
        }
    }

    public void Resync(string value)
    {
        var match = Options.FirstOrDefault(option => option.Value == value);
        if (match is not null && !ReferenceEquals(match, SelectedOption))
        {
            _syncing = true;
            try
            {
                SelectedOption = match;
            }
            finally
            {
                _syncing = false;
            }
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
    private bool _syncing;

    [ObservableProperty]
    private bool _isEnabled;

    public ParamSectionViewModel(MainViewModel owner, ParamSectionDef definition, bool isEnabled)
    {
        _owner = owner;
        OpKey = definition.OpKey;
        Label = owner.Localize(definition.LabelKey);
        IsAdvanced = definition.IsAdvanced;
        _isEnabled = isEnabled;
        Fields = new ObservableCollection<ParamFieldViewModel>();
    }

    public string OpKey { get; }
    public string Label { get; }
    public bool IsAdvanced { get; }
    public bool IsToggleVisible => !IsAdvanced;
    public ObservableCollection<ParamFieldViewModel> Fields { get; }

    public bool IsOff => !IsEnabled;
    public double FieldsOpacity => IsEnabled ? 1 : 0.32;
    public string StateText => IsEnabled ? _owner.Localize("Opt.On") : _owner.Localize("Opt.Off");

    public void SetEnabledSilently(bool value)
    {
        if (IsEnabled == value)
        {
            return;
        }

        _syncing = true;
        try
        {
            IsEnabled = value;
        }
        finally
        {
            _syncing = false;
        }
    }

    partial void OnIsEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(IsOff));
        OnPropertyChanged(nameof(FieldsOpacity));
        OnPropertyChanged(nameof(StateText));

        if (!_syncing)
        {
            _owner.ApplyOp(OpKey, value, this);
        }
    }
}