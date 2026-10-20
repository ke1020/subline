namespace Subline.Services;

public interface ISettingsStore
{
    AppSettings Current { get; }

    string SettingsFilePath { get; }

    void Save();
}