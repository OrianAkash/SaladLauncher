using System.Runtime.InteropServices;

namespace GameLauncher.Services.Sounds;

/// <summary>
/// A music file Windows can play (MP3, FLAC, AAC, WMA, WAV), decoded by Windows itself through Media Foundation's
/// source reader. The launcher asks for the samples instead of handing the file to a player, so it can make every
/// game's music equally loud (<see cref="Leveler"/>).
/// </summary>
internal sealed unsafe partial class WindowsSound : PcmSource
{
    private const uint Audio = 0xFFFFFFFD, Everything = 0xFFFFFFFE; // the first audio stream, all streams (an album's cover is one)

    private static readonly Guid
        MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        IsAudio = new("73647561-0000-0010-8000-00aa00389b71"), IsFloat = new("00000003-0000-0010-8000-00aa00389b71"),
        RateOf = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"), ChannelsOf = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");

    private nint _file, _reader;
    private float[] _samples = [];
    private int _used, _have;

    public WindowsSound(string path)
    {
        var com = CoInitializeEx(0, 0); // this thread in the multithreaded apartment, as the pool's threads are
        nint wanted = 0, real = 0;
        try
        {
            Check(Started.Value, "Media Foundation");
            fixed (char* name = path) Check(MFCreateFile(1, 0, 2, name, out _file), "open"); // to read, while others may write
            Check(MFCreateSourceReaderFromByteStream(_file, 0, out _reader), "no reader for it");
            Check(((delegate* unmanaged[Stdcall]<nint, uint, int, int>)Slot(_reader, 4))(_reader, Everything, 0), "streams");
            Check(((delegate* unmanaged[Stdcall]<nint, uint, int, int>)Slot(_reader, 4))(_reader, Audio, 1), "no sound in it");
            Check(MFCreateMediaType(out wanted), "type");
            Put(wanted, MajorType, IsAudio);
            Put(wanted, SubType, IsFloat);
            Check(((delegate* unmanaged[Stdcall]<nint, uint, uint*, nint, int>)Slot(_reader, 7))(_reader, Audio, null, wanted), "no decoder for it");
            nint type;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(_reader, 6))(_reader, Audio, &type), "type");
            real = type;
            (Rate, Channels) = (Number(real, RateOf), Number(real, ChannelsOf));
            if (Rate is < 8000 or > 384_000 || Channels is < 1 or > 8) throw new InvalidDataException($"{Rate} Hz, {Channels} channels");
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            Release(wanted);
            Release(real);
            if (com >= 0) CoUninitialize();
        }
    }

    public override int Read(Span<float> to)
    {
        var at = 0;
        to = to[..(to.Length / Channels * Channels)];
        while (at < to.Length)
        {
            if (_used >= _have && !Next()) break;
            var count = Math.Min(to.Length - at, _have - _used);
            _samples.AsSpan(_used, count).CopyTo(to[at..]);
            _used += count;
            at += count;
        }
        return at;
    }

    /// <summary>The next bit Windows has decoded, or false at the end.</summary>
    private bool Next()
    {
        if (_reader == 0) return false;
        for (var empty = 0; empty < 1000; empty++)
        {
            uint stream, flags;
            long time;
            nint sample = 0, buffer = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)Slot(_reader, 9))(
                _reader, Audio, 0, &stream, &flags, &time, &sample), "read");
            try
            {
                if (sample != 0)
                {
                    Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(sample, 41))(sample, &buffer), "buffer"); // in one piece
                    byte* bytes;
                    uint most, length;
                    Check(((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &bytes, &most, &length), "lock");
                    var from = new ReadOnlySpan<float>(bytes, (int)(length / 4) / Channels * Channels);
                    if (_samples.Length < from.Length) _samples = new float[from.Length];
                    from.CopyTo(_samples);
                    (_used, _have) = (0, from.Length);
                    ((delegate* unmanaged[Stdcall]<nint, int>)Slot(buffer, 4))(buffer); // unlock
                }
            }
            finally
            {
                Release(buffer);
                Release(sample);
            }
            if ((flags & 0x20) != 0) throw new InvalidDataException("it changes its format on the way");
            if (_used < _have) return true;
            if ((flags & 3) != 0) return false; // the end, or broken from here
        }
        return false;
    }

    public override void Rewind()
    {
        var start = stackalloc long[3]; // PROPVARIANT: a 64 bit number, 0
        (start[0], start[1], start[2]) = (20, 0, 0);
        var plain = Guid.Empty; // counted in 100 ns
        (_used, _have) = (0, 0);
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, long*, int>)Slot(_reader, 8))(_reader, &plain, start), "back to the start");
    }

    /// <summary>Media Foundation, started once and left on: turned off while it still reads ahead in a file it leaves
    /// that file's handles behind.</summary>
    private static readonly Lazy<int> Started = new(() => MFStartup(0x00020070, 1));

    public override void Dispose()
    {
        Release(_reader);
        if (_file != 0) ((delegate* unmanaged[Stdcall]<nint, int>)Slot(_file, 17))(_file); // close
        Release(_file);
        (_reader, _file) = (0, 0);
    }

    private static void Put(nint type, Guid key, Guid value) =>
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(type, 24))(type, &key, &value), "type");

    private static int Number(nint type, Guid key)
    {
        uint value;
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Slot(type, 7))(type, &key, &value), "type");
        return (int)value;
    }

    private static void Check(int result, string what)
    {
        if (result < 0) throw new InvalidDataException($"{what} (0x{result:X8})");
    }

    private static nint Slot(nint thing, int index) => (*(nint**)thing)[index];

    private static void Release(nint thing)
    {
        if (thing != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(thing, 2))(thing);
    }

    [LibraryImport("mfplat.dll")] private static partial int MFStartup(uint version, uint flags);
    [LibraryImport("mfplat.dll")] private static partial int MFCreateFile(int access, int open, int flags, char* path, out nint file);
    [LibraryImport("mfplat.dll")] private static partial int MFCreateMediaType(out nint type);
    [LibraryImport("mfreadwrite.dll")] private static partial int MFCreateSourceReaderFromByteStream(nint file, nint attributes, out nint reader);
    [LibraryImport("ole32.dll")] private static partial int CoInitializeEx(nint reserved, uint how);
    [LibraryImport("ole32.dll")] private static partial void CoUninitialize();
}
