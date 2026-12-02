using System.IO;
using System.Windows.Media;
using Halcyon.Core;

namespace Halcyon.App.Services;

internal enum Sound { Chime, SwishOpen, SwishClose, Tick }

/// <summary>
/// Plays Halcyon's sound effects (see <see cref="SoundSynth"/>), unless they're turned off in Settings.
/// The sounds are written once to the data folder as WAVs; each has two players so a quick repeat doesn't cut the first short.
/// The New Tab page's bubble pops play inside the page instead (halcyon.js).
/// </summary>
internal static class SoundFx
{
    private const int Version = 1; // bump when SoundSynth changes, so the files are written again

    private static readonly Dictionary<Sound, (MediaPlayer A, MediaPlayer B)> Players = [];
    private static readonly Dictionary<Sound, bool> Turn = [];

    /// <summary>Set HALCYON_SOUND_LOG to a file path to log each sound played (verifying the hooks).</summary>
    private static readonly string? Log = Environment.GetEnvironmentVariable("HALCYON_SOUND_LOG");

    public static void Play(Sound sound)
    {
        if (!AppServices.Settings.Current.SoundEffects) return;
        try
        {
            if (!Players.TryGetValue(sound, out var pair))
            {
                var uri = new Uri(FileFor(sound));
                pair = (Open(uri), Open(uri));
                Players[sound] = pair;
            }
            var useB = Turn.GetValueOrDefault(sound);
            Turn[sound] = !useB;
            var p = useB ? pair.B : pair.A;
            p.Stop();  // back to the start
            p.Play();
            if (Log is not null) File.AppendAllText(Log, $"{DateTime.Now:HH:mm:ss.fff}\t{sound}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // No sound is never worth an error.
        }
    }

    private static MediaPlayer Open(Uri uri)
    {
        var p = new MediaPlayer { Volume = 1 }; // the WAVs are already quiet; MediaPlayer's default would halve them
        p.Open(uri);
        return p;
    }

    private static string FileFor(Sound sound)
    {
        var folder = Path.Combine(AppPaths.Root, "Sounds");
        var path = Path.Combine(folder, $"{sound.ToString().ToLowerInvariant()}-v{Version}.wav");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(path, sound switch
            {
                Sound.Chime => SoundSynth.Chime(),
                Sound.SwishOpen => SoundSynth.Swish(rising: true),
                Sound.SwishClose => SoundSynth.Swish(rising: false),
                _ => SoundSynth.Tick(),
            });
        }
        return path;
    }
}
