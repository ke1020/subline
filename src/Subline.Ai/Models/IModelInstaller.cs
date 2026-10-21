namespace Subline.Ai.Models;

public interface IModelInstaller
{
    string ModelsRoot { get; }

    bool IsInstalled(ModelDescriptor model);

    string GetModelPath(ModelDescriptor model);

    IReadOnlyList<InstalledModelInfo> ScanInstalled();

    long GetInstalledSize();

    Task InstallAsync(ModelDescriptor model, IProgress<ModelInstallProgress>? progress,
        CancellationToken cancellationToken);

    Task InstallFromArchiveAsync(ModelDescriptor model, string archivePath,
        IProgress<ModelInstallProgress>? progress, CancellationToken cancellationToken);

    Task DeleteAsync(ModelDescriptor model, CancellationToken cancellationToken);
}