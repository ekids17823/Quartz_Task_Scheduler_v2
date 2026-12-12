using System.Text;

namespace Scheduler.Core.Helpers;

/// <summary>
/// 執行緒安全的尾部輸出緩衝區，僅保留最後指定 KB 的內容並防止高輸出腳本耗盡記憶體。
/// </summary>
public sealed class TailOutputBuffer
{
    private readonly object _sync = new();
    private readonly int _maxKilobytes;
    private readonly int _maxBytes;
    private readonly byte[] _ring;
    private int _start;
    private int _count;
    private bool _truncated;

    public TailOutputBuffer(int maxKilobytes)
    {
        _maxKilobytes = Math.Clamp(maxKilobytes, 1, 1024);
        _maxBytes = _maxKilobytes * 1024;
        _ring = new byte[_maxBytes];
    }

    public void AppendLine(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        Append(text + Environment.NewLine);
    }

    internal void Append(string text)
    {
        var lineBytes = Encoding.UTF8.GetBytes(text);
        lock (_sync)
        {
            if (lineBytes.Length >= _maxBytes)
            {
                Array.Copy(lineBytes, lineBytes.Length - _maxBytes, _ring, 0, _maxBytes);
                _start = 0;
                _truncated = _count != 0 || lineBytes.Length > _maxBytes;
                _count = _maxBytes;
                return;
            }

            foreach (var b in lineBytes)
            {
                int writeIndex = (_start + _count) % _maxBytes;
                if (_count == _maxBytes)
                {
                    _start = (_start + 1) % _maxBytes;
                    _truncated = true;
                }
                else
                {
                    _count++;
                }

                _ring[writeIndex] = b;
            }
        }
    }

    public string BuildString()
    {
        byte[] snapshot;
        bool truncated;
        lock (_sync)
        {
            if (_count == 0)
            {
                return string.Empty;
            }

            snapshot = new byte[_count];
            int firstPart = Math.Min(_count, _maxBytes - _start);
            Array.Copy(_ring, _start, snapshot, 0, firstPart);
            if (_count > firstPart)
            {
                Array.Copy(_ring, 0, snapshot, firstPart, _count - firstPart);
            }

            truncated = _truncated;
        }

        int offset = 0;
        if (truncated)
        {
            // 避免從 UTF-8 多位元組字元中間截斷
            while (offset < snapshot.Length && (snapshot[offset] & 0b1100_0000) == 0b1000_0000)
            {
                offset++;
            }
        }

        string body = Encoding.UTF8.GetString(snapshot, offset, snapshot.Length - offset);
        if (!truncated)
        {
            return body;
        }

        return $"[...已截斷，僅保留最後 {_maxKilobytes} KB...]{Environment.NewLine}{body}";
    }
}
