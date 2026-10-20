namespace Subline.Media;

public sealed record FFmpegProgress(long OutTimeMicroseconds, long Frame, double Speed, bool IsFinished)
{
    public double PercentOf(long totalMicroseconds)
    {
        if (totalMicroseconds <= 0)
        {
            return 0;
        }

        var percent = OutTimeMicroseconds * 100d / totalMicroseconds;
        return Math.Clamp(percent, 0, 100);
    }
}

public sealed class FFmpegProgressParser
{
    private long _outTimeMicroseconds;
    private long _frame;
    private double _speed;

    public bool TryAccept(string line, out FFmpegProgress progress)
    {
        progress = null!;
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var separator = line.IndexOf('=');
        if (separator <= 0)
        {
            return false;
        }

        var key = line[..separator].Trim();
        var value = line[(separator + 1)..].Trim();

        switch (key)
        {
            case "out_time_us":
            case "out_time_ms":
                if (long.TryParse(value, out var microseconds) && microseconds >= 0)
                {
                    _outTimeMicroseconds = microseconds;
                }

                return false;

            case "frame":
                if (long.TryParse(value, out var frame) && frame >= 0)
                {
                    _frame = frame;
                }

                return false;

            case "speed":
                var trimmed = value.TrimEnd('x', 'X');
                _speed = double.TryParse(trimmed, out var speed) ? speed : 0;
                return false;

            case "progress":
                var finished = !string.Equals(value, "continue", StringComparison.OrdinalIgnoreCase);
                progress = new FFmpegProgress(_outTimeMicroseconds, _frame, _speed, finished);
                return true;

            default:
                return false;
        }
    }
}