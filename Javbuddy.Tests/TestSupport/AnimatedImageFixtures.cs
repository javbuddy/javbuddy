namespace Javbuddy.Tests.TestSupport;

/// <summary>Tiny 4x2 images SkiaSharp can't encode itself (made with ffmpeg): a two-frame GIF and WebP, a
/// one-frame GIF, and the first bytes of an MP4 and a WebM file.</summary>
public static class AnimatedImageFixtures
{
    private const string GifPalette = "R0lGODlhBAACAPcfMQAAACQAAEgAAGwAAJAAALQAANgAAPwAAAAkACQkAEgkAGwkAJAkALQkANgkAPwkAABIACRIAEhIAGxIAJBIALRIANhIAPxIAABsACRsAEhsAGxsAJBsALRsANhsAPxsAACQACSQAEiQAGyQAJCQALSQANiQAPyQAAC0ACS0AEi0AGy0AJC0ALS0ANi0APy0AADYACTYAEjYAGzYAJDYALTYANjYAPzYAAD8ACT8AEj8AGz8AJD8ALT8ANj8APz8AAAAVSQAVUgAVWwAVZAAVbQAVdgAVfwAVQAkVSQkVUgkVWwkVZAkVbQkVdgkVfwkVQBIVSRIVUhIVWxIVZBIVbRIVdhIVfxIVQBsVSRsVUhsVWxsVZBsVbRsVdhsVfxsVQCQVSSQVUiQVWyQVZCQVbSQVdiQVfyQVQC0VSS0VUi0VWy0VZC0VbS0Vdi0Vfy0VQDYVSTYVUjYVWzYVZDYVbTYVdjYVfzYVQD8VST8VUj8VWz8VZD8VbT8Vdj8Vfz8VQAAqiQAqkgAqmwAqpAAqrQAqtgAqvwAqgAkqiQkqkgkqmwkqpAkqrQkqtgkqvwkqgBIqiRIqkhIqmxIqpBIqrRIqthIqvxIqgBsqiRsqkhsqmxsqpBsqrRsqthsqvxsqgCQqiSQqkiQqmyQqpCQqrSQqtiQqvyQqgC0qiS0qki0qmy0qpC0qrS0qti0qvy0qgDYqiTYqkjYqmzYqpDYqrTYqtjYqvzYqgD8qiT8qkj8qmz8qpD8qrT8qtj8qvz8qgAA/yQA/0gA/2wA/5AA/7QA/9gA//wA/wAk/yQk/0gk/2wk/5Ak/7Qk/9gk//wk/wBI/yRI/0hI/2xI/5BI/7RI/9hI//xI/wBs/yRs/0hs/2xs/5Bs/7Rs/9hs//xs/wCQ/ySQ/0iQ/2yQ/5CQ/7SQ/9iQ//yQ/wC0/yS0/0i0/2y0/5C0/7S0/9i0//y0/wDY/yTY/0jY/2zY/5DY/7TY/9jY//zY/wD8/yT8/0j8/2z8/5D8/7T8/9j8//z8/yH/C05FVFNDQVBFMi4wAwEAAAAh+QQE";

    public static byte[] AnimatedGif { get; } = Convert.FromBase64String(
        GifPalette + "MgAfACwAAAAABAACAAAIBwAPCBwoMCAAIfkEBTIAAAAsAAAAAAIAAgAACAcAASVLJi0gADs=");

    public static byte[] SingleFrameGif { get; } = Convert.FromBase64String(
        GifPalette + "ZAAfACwAAAAABAACAAAIBwAPCBwoMCAAOw==");

    public static byte[] AnimatedWebp { get; } = Convert.FromBase64String(
        "UklGRqYAAABXRUJQVlA4WAoAAAASAAAAAwAAAQAAQU5JTQYAAAD/////AABBTk1GKAAAAAAAAAAAAAMAAAEAAPQBAABWUDhMDwAAAC8DQAAABxD1j/4HIqL/AQBBTk1GSgAAAAAAAAAAAAMAAAEAAPQBAABWUDhMMgAAAC8DQAAAJyAkICzy/5JujEK2EaBTepnOX+AiICEy128/zH+Ac8jdNEEgm4YkDtKK6H9k");

    /// <summary>An MP4's opening "ftyp" box (isom brand), padded; enough for format detection, not playable.</summary>
    public static byte[] Mp4Header { get; } =
    [
        0x00, 0x00, 0x00, 0x20, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m',
        0x00, 0x00, 0x02, 0x00, (byte)'i', (byte)'s', (byte)'o', (byte)'m', (byte)'i', (byte)'s', (byte)'o', (byte)'2',
        (byte)'a', (byte)'v', (byte)'c', (byte)'1', (byte)'m', (byte)'p', (byte)'4', (byte)'1',
    ];

    /// <summary>A WebM's EBML header (doctype "webm"); enough for format detection, not playable.</summary>
    public static byte[] WebmHeader { get; } =
    [
        0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81, 0x01, 0x42, 0xF7, 0x81, 0x01, 0x42, 0xF2, 0x81, 0x04,
        0x42, 0xF3, 0x81, 0x08, 0x42, 0x82, 0x84, (byte)'w', (byte)'e', (byte)'b', (byte)'m', 0x42, 0x87, 0x81, 0x04,
    ];
}
