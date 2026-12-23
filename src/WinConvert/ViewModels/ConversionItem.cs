using CommunityToolkit.Mvvm.ComponentModel;
using WinConvert.Core;
using WinConvert.Core.Discs;

namespace WinConvert.ViewModels;

public enum ItemState { Reading, Ready, Unsupported, Queued, Converting, WaitingToSend, Sending, Done, NotSent, Skipped, Failed, Canceled }

public sealed partial class ConversionItem : ObservableObject
{
    public ConversionItem(string sourcePath, string? sourceRoot)
    {
        SourcePath = sourcePath;
        SourceRoot = sourceRoot;
        Details = "Reading file…";
    }

    public ConversionItem(DiscInfo disc, DiscTitle title, string baseFolder)
        : this(disc.VirtualPath(title, baseFolder), disc.Kind == DiscKind.AudioCd ? Path.Combine(baseFolder, disc.FolderName) : null)
    {
        Disc = title.Source;
        Info = disc.KnownInfo(title);
        Details = "Reading disc…";
    }

    public DiscSource? Disc { get; }
    public bool IsFromDisc => Disc is not null;
    public bool IsSameDiscTitle(DiscSource other) =>
        Disc is { } d && d.Title == other.Title && d.DiscId == other.DiscId && string.Equals(d.Path, other.Path, StringComparison.OrdinalIgnoreCase);

    public string SourcePath { get; }
    public string? SourceRoot { get; }
    public string FileName => IsFromDisc ? Path.GetFileNameWithoutExtension(SourcePath) : Path.GetFileName(SourcePath);
    public long SourceSize { get; set; }
    public MediaInfo? Info { get; set; }
    public Task? ProbeTask { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(StatusGlyph), nameof(ShowProgress), nameof(IsSuccessTone),
        nameof(IsCriticalTone), nameof(IsAccentTone), nameof(IsNeutralTone),
        nameof(CanShowInFolder), nameof(IsNotSent), nameof(IsCautionTone), nameof(IsReading), nameof(ShowIcon), nameof(CanRemove), nameof(IsQueued), nameof(CanPreview))]
    public partial ItemState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string Details { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowInFolder))]
    public partial string? OutputPath { get; set; }

    public bool ConvertedAsVideo { get; set; }
    public double SendSpeed { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQualityWarning))]
    public partial string? QualityWarning { get; set; }

    public bool HasQualityWarning => QualityWarning is not null;

    public bool CanPreview => Info?.HasVideo == true && State is not (ItemState.Reading or ItemState.Converting or ItemState.WaitingToSend or ItemState.Sending);

    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool IsNotSent => State == ItemState.NotSent;
    public bool IsConverted => State is ItemState.WaitingToSend or ItemState.Sending or ItemState.Done or ItemState.NotSent;
    public bool CanShowInFolder => State is (ItemState.Done or ItemState.NotSent) && OutputPath is not null;
    public bool IsReading => State == ItemState.Reading;
    public bool IsQueued => State is ItemState.Queued or ItemState.WaitingToSend;
    public bool ShowIcon => State != ItemState.Reading;
    public bool ShowProgress => State is ItemState.Converting or ItemState.Queued or ItemState.WaitingToSend or ItemState.Sending;
    public bool CanRemove => !ShowProgress;
    public bool CanConvert => Info is { } info && (info.HasAudio || info.HasVideo);

    public string StatusText => State switch
    {
        ItemState.Reading => "",
        ItemState.Ready => "Ready",
        ItemState.Unsupported => "Can't convert",
        ItemState.Queued => "Waiting",
        ItemState.Converting => $"{Progress:0}%",
        ItemState.WaitingToSend => "Waiting to send",
        ItemState.Sending => $"Sending {Progress:0}%",
        ItemState.Done => "Done",
        ItemState.NotSent => "Not sent",
        ItemState.Skipped => "Skipped",
        ItemState.Failed => "Failed",
        ItemState.Canceled => "Canceled",
        _ => "",
    };

    public string StatusGlyph => State switch
    {
        ItemState.Sending => "\uE898",
        ItemState.NotSent => "\uE7BA",
        ItemState.Done => "",
        ItemState.Failed => "",
        ItemState.Unsupported => "",
        ItemState.Skipped => "",
        ItemState.Canceled => "",
        ItemState.Converting => "",
        ItemState.Queued => "",
        _ => Info?.HasVideo == true ? "" : "",
    };

    public bool IsSuccessTone => State == ItemState.Done;
    public bool IsCriticalTone => State is ItemState.Failed or ItemState.Unsupported;
    public bool IsAccentTone => State is ItemState.Converting or ItemState.Sending;
    public bool IsCautionTone => State == ItemState.NotSent;
    public bool IsNeutralTone => ShowIcon && !IsSuccessTone && !IsCriticalTone && !IsAccentTone && !IsCautionTone;

    public void ResetForRun()
    {
        Progress = 0;
        Error = null;
        OutputPath = null;
        State = ItemState.Queued;
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
        _ => $"{bytes} B",
    };
}
