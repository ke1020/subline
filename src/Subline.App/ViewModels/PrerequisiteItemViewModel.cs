using CommunityToolkit.Mvvm.Input;

namespace Subline.ViewModels;

/// <summary>任务预检发现的一项缺失依赖（运行时或模型），带可选的下载地址。</summary>
public sealed class PrerequisiteItemViewModel
{
    public PrerequisiteItemViewModel(string title, string kind, string? downloadUrl, IRelayCommand? openDownloadCommand)
    {
        Title = title;
        Kind = kind;
        DownloadUrl = downloadUrl;
        OpenDownloadCommand = openDownloadCommand;
    }

    /// <summary>缺失项名称（引擎或模型的显示名）。</summary>
    public string Title { get; }

    /// <summary>缺失项类别与补充说明（如「运行时」「模型」）。</summary>
    public string Kind { get; }

    public string? DownloadUrl { get; }

    public bool CanDownload => !string.IsNullOrWhiteSpace(DownloadUrl) && OpenDownloadCommand is not null;

    public IRelayCommand? OpenDownloadCommand { get; }
}
