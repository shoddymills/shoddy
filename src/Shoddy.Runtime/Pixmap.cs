// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

namespace Shoddy.Runtime;

/// <summary>
/// The pixels behind an Image value: a rectangle that never changes once
/// made. It is named Pixmap because Value already has a field named Image.
///
/// TWO KINDS. A full-colour image holds one packed colour for each pixel,
/// red in the highest byte and alpha in the lowest, which is the order of
/// the scribbler's buffer and of a PNG, and the same number a program sees
/// from Color and ColorA. An indexed image holds one byte for each pixel,
/// an index into a palette the draw supplies. ImageColored turns the
/// second into the first; nothing turns one back.
///
/// THE CALLER CHECKS, THIS CLASS TRUSTS. Sides, positions and colours are
/// taken as valid. The builtins in Engine.cs check every one first and
/// hold the messages, because the errors gate reads that file and no
/// other.
/// </summary>
public sealed class Pixmap
{
    /// <summary>The longest side an image or a canvas may have.</summary>
    public const int MaxSide = 16_384;

    /// <summary>The most pixels an image or a canvas may hold: a full-colour
    /// image then costs at most 256 MiB, the bound a Bytes value has.</summary>
    public const long MaxPixels = 67_108_864;

    public readonly int Width, Height;
    readonly uint[]? colors;    // full colour: one packed RGBA value per pixel, row by row
    readonly byte[]? indexes;   // indexed: one index per pixel, row by row

    Pixmap(int width, int height, uint[]? colors, byte[]? indexes)
    {
        Width = width;
        Height = height;
        this.colors = colors;
        this.indexes = indexes;
    }

    public bool Indexed => indexes != null;

    /// <summary>The indexes of an indexed image, row by row from the top.</summary>
    public ReadOnlySpan<byte> Indexes => indexes;

    /// <summary>Four parts as one colour: red the highest byte, alpha the lowest.</summary>
    public static uint Pack(byte r, byte g, byte b, byte a) =>
        ((uint)r << 24) | ((uint)g << 16) | ((uint)b << 8) | a;

    // ---- making -----------------------------------------------------------

    /// <summary>A full-colour image of one colour.</summary>
    public static Pixmap Filled(int width, int height, uint color)
    {
        var made = new uint[width * height];
        if (color != 0) Array.Fill(made, color);
        return new Pixmap(width, height, made, null);
    }

    /// <summary>A full-colour image over an array the caller hands over.</summary>
    public static Pixmap FromColors(int width, int height, uint[] colors) =>
        new(width, height, colors, null);

    /// <summary>An indexed image over an array the caller hands over.</summary>
    public static Pixmap FromIndexes(int width, int height, byte[] indexes) =>
        new(width, height, null, indexes);

    /// <summary>A full-colour copy of a scribbler's buffer as it stands,
    /// with every pixel's alpha 255, as ScribblerSave treats the buffer.</summary>
    public static Pixmap OfBuffer(int width, int height, byte[] rgba)
    {
        var made = new uint[width * height];
        for (int k = 0, i = 0; k < made.Length; k++, i += 4)
            made[k] = Pack(rgba[i], rgba[i + 1], rgba[i + 2], 255);
        return new Pixmap(width, height, made, null);
    }

    // ---- reading ----------------------------------------------------------

    /// <summary>The colour at (x, y), or the index of an indexed image.</summary>
    public uint At(int x, int y) =>
        indexes != null ? indexes[y * Width + x] : colors![y * Width + x];

    /// <summary>The same kind, size and pixels.</summary>
    public bool SameAs(Pixmap other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (Width != other.Width || Height != other.Height || Indexed != other.Indexed) return false;
        return indexes != null
            ? indexes.AsSpan().SequenceEqual(other.indexes)
            : colors.AsSpan().SequenceEqual(other.colors);
    }

    // ---- derived images: each gives a new value -----------------------------

    /// <summary>The width by height pixels from (x, y), of the same kind.</summary>
    public Pixmap Part(int x, int y, int width, int height)
    {
        if (indexes != null)
        {
            var made = new byte[width * height];
            for (int row = 0; row < height; row++)
                indexes.AsSpan((y + row) * Width + x, width).CopyTo(made.AsSpan(row * width));
            return new Pixmap(width, height, null, made);
        }
        var full = new uint[width * height];
        for (int row = 0; row < height; row++)
            colors.AsSpan((y + row) * Width + x, width).CopyTo(full.AsSpan(row * width));
        return new Pixmap(width, height, full, null);
    }

    /// <summary>Mirrored left to right, top to bottom, or both.</summary>
    public Pixmap Flip(bool across, bool down)
    {
        if (!across && !down) return this;
        if (indexes != null)
        {
            var made = new byte[indexes.Length];
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    made[y * Width + x] = indexes[Source(x, y, across, down)];
            return new Pixmap(Width, Height, null, made);
        }
        var full = new uint[colors!.Length];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                full[y * Width + x] = colors[Source(x, y, across, down)];
        return new Pixmap(Width, Height, full, null);
    }

    int Source(int x, int y, bool across, bool down) =>
        (down ? Height - 1 - y : y) * Width + (across ? Width - 1 - x : x);

    /// <summary>An indexed image as a full-colour one: index i takes entry
    /// i + 1 of the palette, and an index past the end is 0, the
    /// see-through colour.</summary>
    public Pixmap Colored(uint[] palette)
    {
        var made = new uint[indexes!.Length];
        for (int k = 0; k < made.Length; k++)
        {
            byte i = indexes[k];
            made[k] = i < palette.Length ? palette[i] : 0;
        }
        return new Pixmap(Width, Height, made, null);
    }

    // ---- drawing into a scribbler --------------------------------------------

    /// <summary>The largest magnitude a position or a side keeps. Anything
    /// further out is clamped here first, so the sums below cannot overflow
    /// a long and the products below cannot overflow an Int128.</summary>
    const long Far = 1L << 62;

    static long Clip(double d) =>
        double.IsNaN(d) ? 0 : d >= Far ? Far : d <= -Far ? -Far : (long)d;

    /// <summary>Draw this image into a scribbler's buffer at (x, y), scaled
    /// to w by h. Pixel (dx, dy) of the box takes the image pixel at
    /// (floor(dx * Width / w), floor(dy * Height / h)). Each source pixel is
    /// blended by its alpha: a channel becomes (src * a + dst * (255 - a) +
    /// 127) / 255, alpha 0 leaves the buffer as it was, alpha 255 replaces
    /// it, and the buffer pixel's alpha is 255 afterwards. An indexed image
    /// takes its colours from the palette, entry i + 1 for index i; an
    /// index past the end draws nothing.
    ///
    /// The box is cut to the buffer before any pixel is visited, and the
    /// positions are worked out in 64 bits, so a box of any size costs at
    /// most the buffer's pixels. A width or height below 1 draws nothing.</summary>
    public void DrawInto(ScribblerHandle sc, double x, double y, double w, double h, uint[]? palette)
    {
        int bw = sc.Width, bh = sc.Height;
        long X = Clip(x), Y = Clip(y), W = Clip(w), H = Clip(h);
        if (W < 1 || H < 1) return;
        if (X >= bw || Y >= bh || X + W <= 0 || Y + H <= 0) return;

        long dx0 = Math.Max(0, -X), dx1 = Math.Min(W, bw - X);
        long dy0 = Math.Max(0, -Y), dy1 = Math.Min(H, bh - Y);
        int cols = (int)(dx1 - dx0), rows = (int)(dy1 - dy0);

        // The source column of each buffer column and the source row of each
        // buffer row, worked out once: the products can pass 2 ^ 63, so each
        // is an Int128 for the length of one division.
        var sx = new int[cols];
        for (int c = 0; c < cols; c++) sx[c] = (int)((Int128)(dx0 + c) * Width / W);
        var sy = new int[rows];
        for (int r = 0; r < rows; r++) sy[r] = (int)((Int128)(dy0 + r) * Height / H);

        byte[] buf = sc.Pixels;
        int bx0 = (int)(X + dx0), by0 = (int)(Y + dy0);
        for (int r = 0; r < rows; r++)
        {
            int srcRow = sy[r] * Width;
            int i = ((by0 + r) * bw + bx0) * 4;
            for (int c = 0; c < cols; c++, i += 4)
            {
                uint color;
                if (indexes != null)
                {
                    byte k = indexes[srcRow + sx[c]];
                    if (k >= palette!.Length) continue;
                    color = palette[k];
                }
                else color = colors![srcRow + sx[c]];

                byte a = (byte)color;
                if (a == 0) continue;
                byte red = (byte)(color >> 24), green = (byte)(color >> 16), blue = (byte)(color >> 8);
                if (a == 255)
                {
                    buf[i] = red; buf[i + 1] = green; buf[i + 2] = blue;
                }
                else
                {
                    int keep = 255 - a;
                    buf[i] = (byte)((red * a + buf[i] * keep + 127) / 255);
                    buf[i + 1] = (byte)((green * a + buf[i + 1] * keep + 127) / 255);
                    buf[i + 2] = (byte)((blue * a + buf[i + 2] * keep + 127) / 255);
                }
                buf[i + 3] = 255;
            }
        }
    }
}
