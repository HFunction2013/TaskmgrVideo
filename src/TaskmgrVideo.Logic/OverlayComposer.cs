namespace TaskmgrVideo.Logic;

/// <summary>
/// CPU compositor for the GDI overlay: scales the premultiplied frame into the canvas,
/// adds the optional backdrop and the debug border. Pure byte math, so it is testable
/// off Windows.
/// </summary>
public static class OverlayComposer
{

    public static void Compose(
        byte[] canvas,
        int canvasWidth,
        int canvasHeight,
        byte[] frame,
        int frameWidth,
        int frameHeight,
        LayoutBox box,
        float backdropAlpha,
        bool debugBorder)
    {
        var canvasBytes = canvasWidth * canvasHeight * 4;
        var frameBytes = frameWidth * frameHeight * 4;
        if (canvas.Length < canvasBytes || frame.Length < frameBytes)
        {
            // Buffers are allocated by the caller; a size drift would read past the end.
            return;
        }

        Array.Clear(canvas, 0, canvasBytes);

        if (backdropAlpha > 0.01f)
        {
            var alpha = (byte)Math.Clamp(backdropAlpha * 255f, 0f, 255f);
            for (var i = 0; i < canvasBytes; i += 4)
            {
                canvas[i + 3] = alpha;
            }
        }

        if (box.Width >= 1 && box.Height >= 1 && frameWidth > 0 && frameHeight > 0)
        {
            var left = Math.Max(0, (int)MathF.Round(box.X));
            var top = Math.Max(0, (int)MathF.Round(box.Y));
            var right = Math.Min(canvasWidth, (int)MathF.Round(box.X + box.Width));
            var bottom = Math.Min(canvasHeight, (int)MathF.Round(box.Y + box.Height));

            for (var y = top; y < bottom; y++)
            {
                var v = (y - box.Y) / box.Height;
                var sourceY = Math.Clamp((int)(v * frameHeight), 0, frameHeight - 1);
                var sourceRow = sourceY * frameWidth * 4;
                var canvasRow = y * canvasWidth * 4;

                for (var x = left; x < right; x++)
                {
                    var u = (x - box.X) / box.Width;
                    var sourceX = Math.Clamp((int)(u * frameWidth), 0, frameWidth - 1);
                    var from = sourceRow + (sourceX * 4);
                    var to = canvasRow + (x * 4);

                    var alpha = frame[from + 3];
                    if (alpha == 0)
                    {
                        continue;
                    }

                    // Premultiplied source: "over" is a straight add of the colour parts.
                    canvas[to] = Add(canvas[to], frame[from]);
                    canvas[to + 1] = Add(canvas[to + 1], frame[from + 1]);
                    canvas[to + 2] = Add(canvas[to + 2], frame[from + 2]);
                    canvas[to + 3] = Add(canvas[to + 3], alpha);
                }
            }
        }

        if (debugBorder && canvasWidth > 2 && canvasHeight > 2)
        {
            // Premultiplied 0.9 alpha red, two pixels wide.
            const byte r = 197, g = 55, b = 55, a = 229;
            for (var x = 0; x < canvasWidth; x++)
            {
                for (var w = 0; w < 2; w++)
                {
                    Paint(canvas, canvasWidth, x, w, r, g, b, a);
                    Paint(canvas, canvasWidth, x, canvasHeight - 1 - w, r, g, b, a);
                }
            }

            for (var y = 0; y < canvasHeight; y++)
            {
                for (var w = 0; w < 2; w++)
                {
                    Paint(canvas, canvasWidth, w, y, r, g, b, a);
                    Paint(canvas, canvasWidth, canvasWidth - 1 - w, y, r, g, b, a);
                }
            }
        }
    }

    private static void Paint(byte[] canvas, int width, int x, int y, byte r, byte g, byte b, byte a)
    {
        if (x < 0 || y < 0 || x >= width)
        {
            return;
        }

        var offset = ((y * width) + x) * 4;
        if (offset + 3 >= canvas.Length)
        {
            return;
        }

        canvas[offset] = b;
        canvas[offset + 1] = g;
        canvas[offset + 2] = r;
        canvas[offset + 3] = a;
    }

    private static byte Add(byte a, byte b)
    {
        var sum = a + b;
        return (byte)(sum > 255 ? 255 : sum);
    }
}
