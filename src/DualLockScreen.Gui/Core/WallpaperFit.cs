using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DualLockScreen.Core;

/// <summary>
/// 居中裁切（cover）几何计算。
/// 这里的四个公式与 Export-FittedWallpaper.ps1 逐行对应：
///   scale = max(W/sw, H/sh)
///   drawW = ceil(sw * scale), drawH = ceil(sh * scale)
///   x = trunc((W - drawW) / 2), y = trunc((H - drawH) / 2)
/// 预览与实际导出都调用同一份实现，避免"预览好看、锁屏却是黑边"。
/// </summary>
public static class WallpaperFit
{
    public static Rectangle ComputeCoverRect(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetHeight);

        double scale = Math.Max((double)targetWidth / sourceWidth, (double)targetHeight / sourceHeight);
        int drawWidth = (int)Math.Ceiling(sourceWidth * scale);
        int drawHeight = (int)Math.Ceiling(sourceHeight * scale);
        int x = (int)Math.Truncate((targetWidth - drawWidth) / 2.0);
        int y = (int)Math.Truncate((targetHeight - drawHeight) / 2.0);
        return new Rectangle(x, y, drawWidth, drawHeight);
    }

    /// <summary>按目标尺寸渲染裁切结果（内存版），用于副屏预览。</summary>
    public static Bitmap RenderFitted(Image source, int targetWidth, int targetHeight)
    {
        var bitmap = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(source, ComputeCoverRect(source.Width, source.Height, targetWidth, targetHeight));
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 按目标尺寸导出 PNG。先写临时文件再移动，避免中途失败留下半截图片。
    /// 与脚本的差异：这里允许覆盖同名输出（重复应用会重新生成同一路径）。
    /// </summary>
    public static string ExportFittedPng(string sourcePath, int targetWidth, int targetHeight, string outputPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var source = LoadUnlocked(sourcePath);
        using var fitted = RenderFitted(source, targetWidth, targetHeight);

        string tempFile = Path.Combine(directory ?? ".", ".wallpaper-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            fitted.Save(tempFile, ImageFormat.Png);
            File.Move(tempFile, outputPath, overwrite: true);
            return outputPath;
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    /// <summary>以不锁定源文件的方式解码图片（锁屏程序可能同时读取同一文件）。</summary>
    public static Image LoadUnlocked(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        using var stream = new MemoryStream(bytes, writable: false);
        using var decoded = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
        return new Bitmap(decoded);
    }
}
