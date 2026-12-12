namespace UntamedMusicPlayer.Contracts.Models;

public interface IBriefOnlineSongInfo : IBriefSongInfoBase
{
    long ID { get; set; }

    /// <summary>
    /// 音源槽位: 0 是内置音源, 其余是自定义音源
    /// </summary>
    byte SourceSlot { get; set; }
}

public interface IDetailedOnlineSongInfo : IBriefOnlineSongInfo, IDetailedSongInfoBase
{
    string? CoverPath { get; set; }
}
