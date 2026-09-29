using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
var adminPath = Path.Combine(root, "src", "ComunicadorInterno.Admin", "app.ico");
var clientPath = Path.Combine(root, "src", "ComunicadorInterno.Client", "app.ico");

SaveIco(adminPath, Color.FromArgb(34, 170, 90), Color.FromArgb(20, 110, 55));
SaveIco(clientPath, Color.FromArgb(232, 120, 32), Color.FromArgb(180, 80, 10));
Console.WriteLine("Wrote " + adminPath);
Console.WriteLine("Wrote " + clientPath);

static void SaveIco(string path, Color fill, Color accent)
{
    var sizes = new[] { 16, 32, 48, 256 };
    using var ms = new MemoryStream();
    using (var bw = new BinaryWriter(ms))
    {
        bw.Write((short)0);
        bw.Write((short)1);
        bw.Write((short)sizes.Length);
        var images = new byte[sizes.Length][];
        var offsets = new int[sizes.Length];
        var pos = 6 + 16 * sizes.Length;
        for (var i = 0; i < sizes.Length; i++)
        {
            images[i] = MakePng(sizes[i], fill, accent);
            offsets[i] = pos;
            pos += images[i].Length;
        }
        for (var i = 0; i < sizes.Length; i++)
        {
            var s = sizes[i];
            bw.Write((byte)(s >= 256 ? 0 : s));
            bw.Write((byte)(s >= 256 ? 0 : s));
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((short)1);
            bw.Write((short)32);
            bw.Write(images[i].Length);
            bw.Write(offsets[i]);
        }
        foreach (var img in images)
            bw.Write(img);
    }
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, ms.ToArray());
}

static byte[] MakePng(int size, Color fill, Color accent)
{
    using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(bmp))
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        var m = size * 0.08f;
        using var brush = new SolidBrush(fill);
        g.FillEllipse(brush, m, m, size - 2 * m, size - 2 * m);
        using var pen = new Pen(accent, Math.Max(1f, size * 0.06f));
        g.DrawEllipse(pen, m, m, size - 2 * m, size - 2 * m);
        using var font = new Font("Segoe UI", size * 0.42f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var tb = new SolidBrush(Color.White);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("B", font, tb, new RectangleF(0, size * 0.02f, size, size), sf);
    }
    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    return ms.ToArray();
}
