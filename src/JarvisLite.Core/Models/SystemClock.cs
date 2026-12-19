using JarvisLite.Core.Interfaces;

namespace JarvisLite.Core.Models;

public sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.Now;

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
