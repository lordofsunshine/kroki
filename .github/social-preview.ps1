param(
    [string]$LogoPath = "Kroki/Assets/logo.png",
    [string]$OutPath = ".github/social-preview.png"
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$source = @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

public static class SocialPreview
{
    public static void Build(string logoPath, string outPath)
    {
        const int width = 1200;
        const int height = 630;
        Color background = ColorTranslator.FromHtml("#F7F0E8");
        Color ink = ColorTranslator.FromHtml("#262427");
        Color muted = ColorTranslator.FromHtml("#6B655F");
        Color accent = ColorTranslator.FromHtml("#C8F00A");

        using (Bitmap canvas = new Bitmap(width, height))
        using (Graphics g = Graphics.FromImage(canvas))
        using (Image logo = Image.FromFile(logoPath))
        using (Font title = new Font("Segoe UI", 92f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font lead = new Font("Segoe UI", 31f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Font meta = new Font("Segoe UI", 23f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Brush inkBrush = new SolidBrush(ink))
        using (Brush mutedBrush = new SolidBrush(muted))
        using (Brush accentBrush = new SolidBrush(accent))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(background);

            int logoSize = 250;
            g.DrawImage(logo, new Rectangle(90, (height - logoSize) / 2, logoSize, logoSize));

            g.FillRectangle(accentBrush, 388, 196, 8, 128);

            g.DrawString("KROKI", title, inkBrush, 420f, 162f);
            g.DrawString("AI agent for Windows", lead, inkBrush, 424f, 292f);
            g.DrawString("Turns prompts into visual explanations", lead, mutedBrush, 424f, 338f);
            g.DrawString("of code and project structure", lead, mutedBrush, 424f, 384f);
            g.DrawString("C#   /   WPF   /   .NET 10   /   Windows 10 and 11 x64", meta, mutedBrush, 424f, 462f);

            canvas.Save(outPath, ImageFormat.Png);
        }
    }
}
'@

Add-Type -TypeDefinition $source -ReferencedAssemblies "System.Drawing"

$logoFull = (Resolve-Path $LogoPath).Path
$outFull = Join-Path (Get-Location).Path $OutPath
$outDir = Split-Path -Parent $outFull
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }

[SocialPreview]::Build($logoFull, $outFull)
Write-Host "Saved $OutPath"
