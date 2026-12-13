using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GameLauncher.Models;

/// <summary>A Steam game suggested for the name typed in Add game: picking it fixes the spelling and links its art.</summary>
public sealed partial class SteamMatch(uint appId, string name, string? image)
{
    private ImageSource? _picture;

    public uint AppId { get; } = appId;
    public string Name { get; } = name;

    /// <summary>Steam's small wide capsule picture, made on first show (always the UI thread: x:Bind).</summary>
    public ImageSource? Picture => _picture ??= image is null ? null : new BitmapImage(new Uri(image)) { DecodePixelWidth = 160 };

    public override string ToString() => Name; // what the suggestion box reads out and puts in the box
}

/// <summary>Read-only list for the suggestion box. Like GameCollection, it implements the non-generic IList
/// itself so CsWinRT makes its interop at compile time, which Native AOT requires.</summary>
public sealed partial class MatchCollection(List<SteamMatch> items) : System.Collections.IList
{
    public object? this[int index] { get => items[index]; set => throw new NotSupportedException(); }
    public int Count => items.Count;
    public bool IsReadOnly => true;
    public bool IsFixedSize => true;
    public bool IsSynchronized => false;
    public object SyncRoot => items;
    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Contains(object? value) => value is SteamMatch m && items.Contains(m);
    public int IndexOf(object? value) => value is SteamMatch m ? items.IndexOf(m) : -1;
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
    public void CopyTo(Array array, int index) => ((System.Collections.ICollection)items).CopyTo(array, index);
    public System.Collections.IEnumerator GetEnumerator() => items.GetEnumerator();
}
