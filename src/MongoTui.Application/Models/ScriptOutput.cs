using System.IO.MemoryMappedFiles;
using System.Text;
using MongoTui.Application.Abstractions.Process;

namespace MongoTui.Application.Models;

/// <summary>Owns one run's transcript and a bounded preview for the result pane.</summary>
public sealed class ScriptOutput : IAsyncDisposable
{
    public const int PreviewCharacters = 64 * 1024;
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(80);

    private readonly SemaphoreSlim _write = new(1);
    private readonly Queue<string> _preview = new();
    private FileStream? _file;
    private long _length;
    private long _lineBreaks;
    private int _previewLength;
    private int _firstOffset;
    private bool _disposed, _lastWasError;
    private char _lastCharacter;

    public long Length => Interlocked.Read(ref _length);

    public (string Text, bool HasEarlierOutput) ReadPreview() => ReadPreview(out _);

    public (string Text, bool HasEarlierOutput) ReadPreview(out long firstLine)
    {
        lock (_preview)
        {
            var builder = new StringBuilder(_previewLength);
            var offset = _firstOffset;
            foreach (var chunk in _preview)
            {
                builder.Append(chunk.AsSpan(offset));
                offset = 0;
            }
            var text = builder.ToString();
            firstLine = _lineBreaks - text.AsSpan().Count('\n');
            return (text, _previewLength < _length);
        }
    }

    public async ValueTask AppendAsync(ProcessOutput output)
    {
        if (output.Text.Length == 0) return;
        await _write.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            var text = Format(output);
            if (_file is null && _length + text.Length > PreviewCharacters)
                await SpillAsync().ConfigureAwait(false);
            if (_file is not null)
                await _file.WriteAsync(Encoding.UTF8.GetBytes(text)).ConfigureAwait(false);

            AddPreview(text);
            _lastWasError = output.IsStandardError;
            _lastCharacter = output.Text[^1];
        }
        finally { _write.Release(); }
    }

    /// <summary>Opens a reader for the full transcript. The caller owns the reader.</summary>
    public async ValueTask<Stream> OpenReadAsync(CancellationToken cancellationToken)
    {
        await _write.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_file is null)
                return new MemoryStream(Encoding.UTF8.GetBytes(ReadPreview().Text), writable: false);
            if (OperatingSystem.IsWindows())
                return new FileStream(_file.Name, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);

            // The mapping retains the anonymous file even if the run closes during a download.
            using var mapping = MemoryMappedFile.CreateFromFile(_file, null, 0, MemoryMappedFileAccess.Read,
                HandleInheritability.None, leaveOpen: true);
            return mapping.CreateViewStream(0, _file.Length, MemoryMappedFileAccess.Read);
        }
        finally { _write.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await _write.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            if (_file is not null) await _file.DisposeAsync().ConfigureAwait(false);
        }
        finally { _write.Release(); }
    }

    private string Format(ProcessOutput output)
    {
        if (output.IsStandardError == _lastWasError) return output.Text;
        var separator = _length > 0 && _lastCharacter != '\n' ? "\n" : string.Empty;
        return separator + (output.IsStandardError ? "[stderr] " : string.Empty) + output.Text;
    }

    private async Task SpillAsync()
    {
        var options = new FileStreamOptions
        {
            Access = FileAccess.ReadWrite,
            Mode = FileMode.CreateNew,
            Share = FileShare.Read | FileShare.Delete,
            BufferSize = 1,
            Options = OperatingSystem.IsWindows() ? FileOptions.Asynchronous | FileOptions.DeleteOnClose : FileOptions.Asynchronous,
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        _file = new FileStream(Path.Combine(Path.GetTempPath(), $"mongotui-output-{Guid.NewGuid():N}.txt"), options);
        if (!OperatingSystem.IsWindows()) File.Delete(_file.Name);
        await _file.WriteAsync(Encoding.UTF8.GetBytes(ReadPreview().Text)).ConfigureAwait(false);
    }

    private void AddPreview(string text)
    {
        lock (_preview)
        {
            Interlocked.Add(ref _length, text.Length);
            _lineBreaks += text.AsSpan().Count('\n');
            var start = Math.Max(0, text.Length - PreviewCharacters);
            if (start > 0)
            {
                _preview.Clear();
                _firstOffset = _previewLength = 0;
            }
            if (start > 0 && char.IsLowSurrogate(text[start])) start++;
            _preview.Enqueue(text[start..]);
            _previewLength += text.Length - start;
            while (_previewLength > PreviewCharacters)
            {
                var first = _preview.Peek();
                var discard = Math.Min(_previewLength - PreviewCharacters, first.Length - _firstOffset);
                _firstOffset += discard;
                if (_firstOffset < first.Length && char.IsLowSurrogate(first[_firstOffset]))
                {
                    _firstOffset++;
                    discard++;
                }
                _previewLength -= discard;
                if (_firstOffset < first.Length) break;
                _preview.Dequeue();
                _firstOffset = 0;
            }
        }
    }
}
