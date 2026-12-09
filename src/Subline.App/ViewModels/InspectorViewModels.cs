using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Core;

namespace Subline.ViewModels;

public sealed class ParamOptionViewModel
{
    public ParamOptionViewModel(string value, string display, string? hint = null, string? toolTip = null)
    {
        Value = value;
        Display = display;
        Hint = hint;
        ToolTip = string.IsNullOrWhiteSpace(toolTip) ? hint : toolTip;
    }

    public string Value { get; }
    public string Display { get; }

    /// <summary>选项注解（如支持语言 / 音色推荐语言）：下拉里跟在名称后面，太长会被省略号截断。</summary>
    public string? Hint { get; }

    /// <summary>悬停提示用的完整说明；没有单独给时与 <see cref="Hint"/> 相同。</summary>
    public string? ToolTip { get; }

    public bool HasHint => !string.IsNullOrWhiteSpace(Hint);

    /// <summary>可搜索下拉控件选中后会用 ToString 回填文本框，这里直接给显示名。</summary>
    public override string ToString() => Display;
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
    private string? _hint;

    /// <summary>
    /// 字段级的「不适用 / 会降级」提示（例如缺 ffmpeg 时的字幕驱动对齐）。
    /// 与 <see cref="Hint"/> 分开：Hint 只在悬停时可见，而这类信息必须一直看得见。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    private string? _warning;

    public bool HasWarning => !string.IsNullOrEmpty(Warning);

    [ObservableProperty]
    private bool _isVisible = true;

    public abstract string DisplayText { get; }

    [ObservableProperty]
    private bool _isOverridden;
}

public sealed partial class ToggleFieldViewModel : ParamFieldViewModel
{
    private bool _syncing;

    [ObservableProperty]
    private bool _isChecked;

    public ToggleFieldViewModel(MainViewModel owner, string key, string label, bool isOverridden, bool value)
        : base(owner, key, label, isOverridden)
    {
        _isChecked = value;
    }

    public override string DisplayText => Owner.Localize(IsChecked ? "Opt.On" : "Opt.Off");

    partial void OnIsCheckedChanged(bool value)
    {
        if (_syncing)
        {
            return;
        }

        _syncing = true;
        try
        {
            Owner.ApplyParam(Key, value ? "true" : "false");
        }
        finally
        {
            _syncing = false;
        }
    }
}

public sealed partial class NoteFieldViewModel : ParamFieldViewModel
{
    public NoteFieldViewModel(MainViewModel owner, string key, string label, bool isOverridden)
        : base(owner, key, label, isOverridden)
    {
    }

    public override string DisplayText => Label;
}

public sealed partial class SelectFieldViewModel : ParamFieldViewModel
{
    private readonly Func<string, string?>? _hintFactory;
    private readonly Func<string, string?>? _warningFactory;
    private bool _syncing;

    [ObservableProperty]
    private ParamOptionViewModel? _selectedOption;

    public SelectFieldViewModel(MainViewModel owner, string key, string label, bool isOverridden,
        IReadOnlyList<ParamOption> options, string value, Func<string, string?>? hintFactory = null,
        Func<string, string?>? warningFactory = null,
        Func<string, (string? Hint, string? ToolTip)>? optionHintFactory = null)
        : base(owner, key, label, isOverridden)
    {
        _hintFactory = hintFactory;
        _warningFactory = warningFactory;
        Options = options
            .Select(option =>
            {
                var (hint, toolTip) = optionHintFactory?.Invoke(option.Value) ?? (null, null);
                return new ParamOptionViewModel(option.Value, owner.Localize(option.LabelKey), hint, toolTip);
            })
            .ToList();

        _selectedOption = Options.FirstOrDefault(option => option.Value == value) ?? Options.FirstOrDefault();
        Hint = _hintFactory?.Invoke(_selectedOption?.Value ?? value);
        Warning = _warningFactory?.Invoke(_selectedOption?.Value ?? value);

        // Hint 由外部在构造后补写（如编码器探测结果），选项提示要跟着重算。
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Hint))
            {
                OnPropertyChanged(nameof(OptionToolTip));
            }
        };
    }

    public IReadOnlyList<ParamOptionViewModel> Options { get; }
    public override string DisplayText => SelectedOption?.Display ?? string.Empty;

    /// <summary>下拉的悬停提示：优先显示当前选项的完整说明，没有注解时退回字段级说明。</summary>
    public string? OptionToolTip => SelectedOption?.ToolTip ?? Hint;

    /// <summary>外部状态（如 ffmpeg 是否可用）变化后重算提示。</summary>
    public void RefreshWarning()
        => Warning = _warningFactory?.Invoke(SelectedOption?.Value ?? string.Empty);

    partial void OnSelectedOptionChanged(ParamOptionViewModel? value)
    {
        Hint = value is null ? null : _hintFactory?.Invoke(value.Value);
        Warning = value is null ? null : _warningFactory?.Invoke(value.Value);
        OnPropertyChanged(nameof(OptionToolTip));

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

/// <summary>
/// 可输入搜索的下拉：选项多时（如 102 种目标语言）边输边过滤，选中才写回参数。
/// 只输入不选中的文本不会落盘，避免把半截关键词当成目标语言。
/// </summary>
public sealed partial class SearchFieldViewModel : ParamFieldViewModel
{
    private readonly IReadOnlyList<ParamOptionViewModel> _all;

    [ObservableProperty]
    private ParamOptionViewModel? _selectedOption;

    [ObservableProperty]
    private string _text;

    /// <summary>候选浮层的展开状态：输入时自动展开，也可以点右侧的下拉按钮手动展开。</summary>
    [ObservableProperty]
    private bool _isDropDownOpen;

    public SearchFieldViewModel(MainViewModel owner, string key, string label, bool isOverridden,
        IReadOnlyList<ParamOption> options, string value)
        : base(owner, key, label, isOverridden)
    {
        _all = options
            .Select(option => new ParamOptionViewModel(option.Value, owner.Localize(option.LabelKey)))
            .ToList();

        _selectedOption = _all.FirstOrDefault(option =>
            string.Equals(option.Value, value, StringComparison.OrdinalIgnoreCase));
        _text = _selectedOption?.Display ?? value;
        RefillSuggestions(_text);
    }

    /// <summary>输入框当前展示的候选（按输入过滤后的结果）。</summary>
    public ObservableCollection<ParamOptionViewModel> Suggestions { get; } = new();

    public override string DisplayText => string.IsNullOrWhiteSpace(Text) ? "—" : Text;

    /// <summary>输入框里有内容时才显示「清除选择」按钮。</summary>
    public bool HasSelection => !string.IsNullOrWhiteSpace(Text);

    partial void OnTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasSelection));

        // 选中项回填文本时会再触发一次这里；此时候选项不需要重算，
        // 清空重填会让列表控件以为选中项被移出候选而把选择丢掉。
        if (SelectedOption is not null
            && string.Equals(value, SelectedOption.Display, StringComparison.Ordinal))
        {
            return;
        }

        RefillSuggestions(value);
        IsDropDownOpen = Suggestions.Count > 0;
    }

    partial void OnSelectedOptionChanged(ParamOptionViewModel? value)
    {
        if (value is null)
        {
            return;
        }

        Text = value.Display;
        IsDropDownOpen = false;
        Owner.ApplyParam(Key, value.Value);
    }

    /// <summary>
    /// 展开 / 收起完整候选清单。整块字段按下时由窗口（MainWindow）调用，输入框和右侧箭头都算，
    /// 不再依赖按钮的 Click——之前靠 Click 触发时，第一次按下常常没有落到候选浮层上，要连点几次。
    /// 展开时给完整清单：输入框里显示的是选中项名称，不该据此过滤。
    /// </summary>
    public void ToggleDropDown()
    {
        if (IsDropDownOpen)
        {
            IsDropDownOpen = false;
            return;
        }

        // 候选列表第一次创建时，会把当前的 SelectedItem 回填成一次「改选」：
        // 参数被写回（文件模式就会冒出黄色覆盖点），浮层刚展开又被收起，
        // 表现就是第一下点击只多了个黄点、第二下才真正展开。
        // 展开前先断开当前选中项，列表里就不会带回旧值。
        SelectedOption = null;

        RefillSuggestions(null);
        IsDropDownOpen = Suggestions.Count > 0;
    }

    /// <summary>
    /// 清除已选语言：移除本文件覆盖 / 分组取值，回落到默认语言，输入框同步显示回落后的语言。
    /// </summary>
    [RelayCommand]
    private void ClearSelection()
    {
        var fallback = Owner.ClearParam(Key);

        SelectedOption = null;
        IsDropDownOpen = false;
        Text = _all.FirstOrDefault(option =>
            string.Equals(option.Value, fallback, StringComparison.OrdinalIgnoreCase))?.Display ?? string.Empty;
        IsDropDownOpen = false;
    }

    private void RefillSuggestions(string? query)
    {
        var keyword = query?.Trim() ?? string.Empty;

        // 输入框里显示的就是当前选中项时等同于「没输入关键词」，否则候选只剩这一条。
        if (SelectedOption is not null
            && string.Equals(keyword, SelectedOption.Display, StringComparison.OrdinalIgnoreCase))
        {
            keyword = string.Empty;
        }

        Suggestions.Clear();
        foreach (var option in _all)
        {
            if (keyword.Length == 0
                || option.Display.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || option.Value.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                Suggestions.Add(option);
            }
        }
    }
}

/// <summary>路径 / 自由文本字段：可直接编辑，右侧带「浏览」按钮；提示词这类长文本用多行输入。</summary>
public sealed partial class PathFieldViewModel : ParamFieldViewModel
{
    private readonly Func<CancellationToken, Task<string?>>? _picker;
    private bool _syncing;

    [ObservableProperty]
    private string _text;

    public PathFieldViewModel(MainViewModel owner, string key, string label, bool isOverridden, string value,
        Func<CancellationToken, Task<string?>>? picker = null, bool isMultiline = false)
        : base(owner, key, label, isOverridden)
    {
        _picker = picker;
        _text = value;
        IsMultiline = isMultiline;
    }

    public bool CanBrowse => _picker is not null;

    public bool IsMultiline { get; }

    /// <summary>多行输入框的最小高度；单行路径框保持默认行高。</summary>
    public double InputMinHeight => IsMultiline ? 72 : 0;

    public override string DisplayText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Text))
            {
                return "—";
            }

            if (IsMultiline)
            {
                // 折叠状态下只露出开头，避免整段提示词挤进参数节标题。
                var prompt = Text.ReplaceLineEndings(" ").Trim();
                return prompt.Length <= 20 ? prompt : prompt[..20] + "…";
            }

            var name = Path.GetFileName(Text);
            return string.IsNullOrEmpty(name) ? Text : name;
        }
    }

    [RelayCommand]
    private async Task BrowseAsync(CancellationToken cancellationToken)
    {
        if (_picker is null)
        {
            return;
        }

        var path = await _picker(cancellationToken);
        if (!string.IsNullOrWhiteSpace(path))
        {
            Text = path;
        }
    }

    partial void OnTextChanged(string value)
    {
        if (_syncing)
        {
            return;
        }

        _syncing = true;
        try
        {
            Owner.ApplyParam(Key, value ?? string.Empty);
        }
        finally
        {
            _syncing = false;
        }

        OnPropertyChanged(nameof(DisplayText));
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
    public override string DisplayText => Display;

    partial void OnValueChanged(double value)
        => Owner.ApplyParam(Key, Math.Round(value).ToString(CultureInfo.InvariantCulture));
}


public sealed partial class SegmentViewModel : ObservableObject
{
    private readonly SegmentsFieldViewModel _field;
    private bool _syncing;

    [ObservableProperty]
    private string _start;

    [ObservableProperty]
    private string _end;

    [ObservableProperty]
    private string? _errorKey;

    public SegmentViewModel(SegmentsFieldViewModel field, string start, string end)
    {
        _field = field;
        _start = start;
        _end = end;
    }

    public bool IsInvalid => ErrorKey is not null;

    public string? ErrorText => ErrorKey is null ? null : _field.Localize(ErrorKey);

    partial void OnStartChanged(string value)
    {
        if (_syncing)
        {
            return;
        }

        if (_field.TryApplyPaste(this, value))
        {
            return;
        }

        _field.Push();
    }

    partial void OnEndChanged(string value)
    {
        if (_syncing)
        {
            return;
        }

        if (_field.TryApplyPaste(this, value))
        {
            return;
        }

        _field.Push();
    }

    public void Normalize()
    {
        _syncing = true;

        if (MediaParameterResolver.TryParseTimecode(Start, out var start))
        {
            Start = SegmentTimecode.Format(start);
        }

        if (MediaParameterResolver.TryParseTimecode(End, out var end))
        {
            End = SegmentTimecode.Format(end);
        }

        _syncing = false;
    }

    public void ApplyRange(TimeSpan start, TimeSpan end)
    {
        _syncing = true;
        Start = SegmentTimecode.Format(start);
        End = SegmentTimecode.Format(end);
        _syncing = false;
    }

    public void Validate()
    {
        if (!MediaParameterResolver.TryParseTimecode(Start, out var start) ||
            !MediaParameterResolver.TryParseTimecode(End, out var end))
        {
            ErrorKey = "Inspector.Segments.InvalidFormat";
            return;
        }

        ErrorKey = end <= start ? "Inspector.Segments.InvalidRange" : null;
    }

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

        RefreshValidation();
    }

    public ObservableCollection<SegmentViewModel> Segments { get; } = new();

    public bool IsEmpty => Segments.Count == 0;
    public override string DisplayText => Localize("Inspector.Summary.Segments", Segments.Count);

    public bool HasInvalid => Segments.Any(segment => segment.IsInvalid);

    public string InvalidText => HasInvalid
        ? Localize("Inspector.Segments.InvalidCount", Segments.Count(segment => segment.IsInvalid))
        : string.Empty;

    internal string Localize(string key, params object?[] args) => Owner.Localize(key, args);

    [RelayCommand]
    private void AddSegment()
    {
        var start = TimeSpan.Zero;
        var length = TimeSpan.FromSeconds(30);

        if (Segments.Count > 0)
        {
            var last = Segments[^1];
            if (MediaParameterResolver.TryParseTimecode(last.End, out var lastEnd))
            {
                start = lastEnd;

                if (MediaParameterResolver.TryParseTimecode(last.Start, out var lastStart) && lastEnd > lastStart)
                {
                    length = lastEnd - lastStart;
                }
            }
        }

        Segments.Add(new SegmentViewModel(this, SegmentTimecode.Format(start), SegmentTimecode.Format(start + length)));
        OnPropertyChanged(nameof(IsEmpty));
        Push();
    }

    public void Delete(SegmentViewModel segment)
    {
        Segments.Remove(segment);
        OnPropertyChanged(nameof(IsEmpty));
        Push();
    }

    public bool TryApplyPaste(SegmentViewModel target, string? text)
    {
        if (!SegmentTimecode.TryParseRanges(text, out var ranges) || !Segments.Contains(target))
        {
            return false;
        }

        target.ApplyRange(ranges[0].Start, ranges[0].End);

        var index = Segments.IndexOf(target);
        for (var i = 1; i < ranges.Count; i++)
        {
            Segments.Insert(index + i,
                new SegmentViewModel(this, SegmentTimecode.Format(ranges[i].Start), SegmentTimecode.Format(ranges[i].End)));
        }

        OnPropertyChanged(nameof(IsEmpty));
        Push();
        return true;
    }

    public void Push()
    {
        foreach (var segment in Segments)
        {
            segment.Normalize();
        }

        var items = Segments.Select(segment => new SegmentRange(segment.Start, segment.End)).ToList();
        Owner.ApplySegments(Key, items);
        RefreshValidation();
    }

    private void RefreshValidation()
    {
        foreach (var segment in Segments)
        {
            segment.Validate();
        }

        OnPropertyChanged(nameof(HasInvalid));
        OnPropertyChanged(nameof(InvalidText));
    }
}

public sealed partial class ParamSectionViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private bool _syncing;

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSummaryVisible))]
    private bool _isExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSummaryVisible))]
    private string _summaryText = string.Empty;

    public ParamSectionViewModel(MainViewModel owner, ParamSectionDef definition, bool isEnabled,
        bool isReorderable, bool isExpanded)
    {
        _owner = owner;
        OpKey = definition.OpKey;
        Label = owner.Localize(definition.LabelKey);
        IsAdvanced = definition.IsAdvanced;
        IsReorderable = isReorderable;
        _isEnabled = isEnabled;
        _isExpanded = isExpanded;
        Fields = new ObservableCollection<ParamFieldViewModel>();
    }

    public string OpKey { get; }
    public string Label { get; }
    public bool IsAdvanced { get; }
    public bool IsReorderable { get; }
    public bool IsToggleVisible => !IsAdvanced;
    public ObservableCollection<ParamFieldViewModel> Fields { get; }

    [ObservableProperty]
    private bool _isDragging;

    [ObservableProperty]
    private bool _isDropTarget;

    [ObservableProperty]
    private bool _isDropBefore;

    [ObservableProperty]
    private bool _isDropAfter;

    public bool IsOff => !IsEnabled;
    public double FieldsOpacity => IsEnabled ? 1 : 0.32;
    public string StateText => IsEnabled ? _owner.Localize("Opt.On") : _owner.Localize("Opt.Off");
    public bool IsSummaryVisible => !IsExpanded && IsEnabled && SummaryText.Length > 0;

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    public void RefreshSummary()
    {
        var parts = Fields
            .Select(field => field.DisplayText)
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Take(2);

        SummaryText = string.Join(" · ", parts);
    }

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
        OnPropertyChanged(nameof(IsSummaryVisible));

        if (_syncing)
        {
            return;
        }

        if (value && !IsExpanded)
        {
            IsExpanded = true;
        }

        _owner.ApplyOp(OpKey, value, this);
    }

    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSummaryVisible));

        if (!_syncing)
        {
            _owner.SetSectionExpanded(OpKey, value);
        }
    }
}