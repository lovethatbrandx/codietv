namespace Codie.Companion.Capture.Tests;

/// <summary>
/// A genuinely encoded baseline JPEG (96×64, quality 80) embedded as base64 — SOI, APP0 JFIF,
/// DQT, SOF0, DHT×2, SOS, entropy data, EOI — the marker layout FakeJpeg.Create never produces
/// (it puts SOF0 immediately after SOI, so the dimension walker skips nothing).
///
/// LIMITATION (documented per review item 15): real ENCODE behavior — quality→size convergence,
/// scale-filter output — requires a live ffmpeg and cannot be exercised without it; the ladder's
/// size decisions remain byte-length based. Real-ffmpeg encode verification is a hardware-probe
/// Q-item (same as the embedded ASS→SRT conversion path).
/// </summary>
internal static class RealJpegFixture
{
    private const string Base64 =
        "/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAcFBQYFBAcGBQYIBwcIChELCgkJChUPEAwRGBUaGRgVGBcbHichGx0lHRcYIi4iJSgpKywrGiAvMy8qMicqKyr/2wBDAQcICAoJChQLCxQqHBgcKioqKioqKioqKioqKioqKioqKioqKioqKioqKioqKioqKioqKioqKioqKioqKioqKir/wAARCABAAGADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDpNN8T+GPGOmW+j+NLWLTbqCOOKDU7ZVTIU4C8LiMYPQ5T7x+XArnPFngDWPCchknT7XYnJW7gUlVG7AD/ANwnI46c4BODXL11fhXx/qPhuA2E8aalpDq6vYT42/MOcMQcD1HIOW4yc1J+iPD1cO+bDarrF/8Atr6em3ocpRXp2oeCNF8Z2s2r/D25RZg26502b92IyVyFQY+U5BHUoSThgFxXm91aXNjcvbXtvLbTpjdFMhRlyMjIPI4INB04fFU690tJLdPdENFFFB1BRRRQAUUUUAFFFFABRRRQBZ0/ULvStQhvtOne3uYG3RyJ1B/qD0IPBBwa9Fs/Fnh3xzZxab47hSyv0VEj1aEBWchjwTtOwfNznKcsflwK8xooOWvhadezekls1uv67bHUeLPAGseE5DJOn2uxOSt3ApKqN2AH/uE5HHTnAJwa5eum8M+OdT8No1qQl/pkq7JbC6JaPaTlgo/hJyw6EHPIPFdFeeEdD8awS6n4BuEt7ws7zaRcsqMoAHKKM7QSR3K/PjK4xQc6xFTD+7idv5lt810/I83oqa6tLmxuXtr23ltp0xuimQoy5GRkHkcEGoaD0U01dBRRRQMKKKKACiiigAooooAKmtbu5sblLmyuJbadM7ZYXKMuRg4I5HBIqGigTSasz07T/G+i+M7WHSPiFbIswbbbalD+7EZK4LOc/KcgHoUJIyoC5rnPFXgDUfDcAv4JE1LSHVGS/gxt+YcZUE4HoeQcrzk4rlK6jwn4/wBY8JyCOB/tdicBrSdiVUbskp/cJyeenOSDgUHmvDVMO+bC7fyvb5Po/wADl6K9OvPCfh3xzZy6l4EmSyv0V3k0mYhWchhyBuOwfNxjKcqPlwa861DT7vStQmsdRge3uYG2yRv1B/qD1BHBByKDpoYqnXulpJbp7r+u+xWooooOoKKKKACiiigAooooAKKKKAJrW7ubG5S5sriW2nTO2WFyjLkYOCORwSK9I0/xvovjO1h0j4hWyLMG222pQ/uxGSuCznPynIB6FCSMqAua8xooOXEYWnXs3pJbNbo6vxV4A1Hw3AL+CRNS0h1Rkv4MbfmHGVBOB6HkHK85OK5Suo8J+P8AWPCcgjgf7XYnAa0nYlVG7JKf3Ccnnpzkg4FdNeeE/Dvjmzl1LwJMllforvJpMxCs5DDkDcdg+bjGU5UfLg0HMsTVwz5cTquklt/28unrt6H/2Q==";

    public static byte[] Bytes { get; } = Convert.FromBase64String(Base64);

    public static int Width => 96;

    public static int Height => 64;
}
