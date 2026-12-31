namespace TaskmgrVideo.Logic;

/// <summary>What the player does when one of its playback keys is pressed.</summary>
public enum PlayerCommand
{
    TogglePause,
    SeekBackward,
    SeekForward,
    VolumeUp,
    VolumeDown,
    ToggleMute,
}

/// <summary>
/// Playback keys: Space = pause/resume, Left/Right = seek -/+ 5 s,
/// Up/Down = volume +/- 5, M = mute toggle. Only these keys are intercepted, and
/// only while the Task Manager window owns the foreground.
/// </summary>
public static class PlayerHotkeys
{
    public const int VolumeStep = 5;

    public const double SeekSeconds = 5;

    public const int VolumeMin = 0;

    public const int VolumeMax = 100;

    // Win32 virtual-key codes (VK_SPACE, VK_LEFT, VK_UP, VK_RIGHT, VK_DOWN, 'M').
    public const int VkSpace = 0x20;

    public const int VkLeft = 0x25;

    public const int VkUp = 0x26;

    public const int VkRight = 0x27;

    public const int VkDown = 0x28;

    public const int VkM = 0x4D;

    public static PlayerCommand? Map(int virtualKey) => virtualKey switch
    {
        VkSpace => PlayerCommand.TogglePause,
        VkLeft => PlayerCommand.SeekBackward,
        VkRight => PlayerCommand.SeekForward,
        VkUp => PlayerCommand.VolumeUp,
        VkDown => PlayerCommand.VolumeDown,
        VkM => PlayerCommand.ToggleMute,
        _ => null,
    };

    /// <summary>Applies a volume command to a 0..100 volume, clamped to that range.</summary>
    public static int AdjustVolume(int volume, PlayerCommand command)
    {
        var next = command switch
        {
            PlayerCommand.VolumeUp => volume + VolumeStep,
            PlayerCommand.VolumeDown => volume - VolumeStep,
            _ => volume,
        };

        return Math.Clamp(next, VolumeMin, VolumeMax);
    }
}

/// <summary>Seek arithmetic shared by hotkeys and tests.</summary>
public static class SeekMath
{
    /// <summary>
    /// Resolves a relative seek. With a known duration the result stays inside the
    /// clip: looping wraps around, otherwise it clamps to the ends. Without a
    /// duration the result simply never goes below zero.
    /// </summary>
    public static TimeSpan Resolve(TimeSpan current, double deltaSeconds, TimeSpan? duration, bool loop)
    {
        var target = current.TotalSeconds + deltaSeconds;
        var total = duration is { Ticks: > 0 } d ? d.TotalSeconds : 0;
        if (total > 0)
        {
            if (loop)
            {
                target %= total;
                if (target < 0)
                {
                    target += total;
                }
            }
            else
            {
                target = Math.Clamp(target, 0, total);
            }
        }
        else if (target < 0)
        {
            target = 0;
        }

        return TimeSpan.FromSeconds(target);
    }
}
