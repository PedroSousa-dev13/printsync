using System.Drawing;
using System.IO;
using PrintSync.Services;
using PrintSync.Services.Editor;

namespace PrintSync.Tests;

public class M20CollageTests
{
    private static readonly Size[] Four = [new(400, 200), new(400, 200), new(400, 200), new(400, 200)];

    [Fact]
    public void ComputeLayout_GridFourImages_TwoByTwoWithExactPaddingAndMargin()
    {
        var options = new CollageOptions { Layout = CollageComposer.LayoutGrid, Padding = 16, Margin = 20, Columns = 2 };
        CollageLayout layout = CollageComposer.ComputeLayout(Four, options);

        Assert.Equal(2 * 400 + 16 + 2 * 20, layout.CanvasWidth);
        Assert.Equal(2 * 200 + 16 + 2 * 20, layout.CanvasHeight);
        Assert.Equal(4, layout.Cells.Count);
        Assert.Equal(new Rectangle(20, 20, 400, 200), layout.Cells[0]);
        Assert.Equal(new Rectangle(436, 20, 400, 200), layout.Cells[1]);
        Assert.Equal(new Rectangle(20, 236, 400, 200), layout.Cells[2]);
        Assert.Equal(new Rectangle(436, 236, 400, 200), layout.Cells[3]);
        Assert.Equal(layout.Cells, layout.ImageRects);
    }

    [Fact]
    public void ComputeLayout_StackVertical_SumsHeightsAndPaddings()
    {
        var options = new CollageOptions { Layout = CollageComposer.LayoutStackVertical, Padding = 10, Margin = 12, CellWidth = 200 };
        CollageLayout layout = CollageComposer.ComputeLayout([new Size(200, 100), new Size(200, 150)], options);

        Assert.Equal(200 + 24, layout.CanvasWidth);
        Assert.Equal(100 + 10 + 150 + 24, layout.CanvasHeight);
        Assert.Equal(new Rectangle(12, 12, 200, 100), layout.Cells[0]);
        Assert.Equal(new Rectangle(12, 122, 200, 150), layout.Cells[1]);
    }

    [Fact]
    public void ComputeLayout_StackHorizontal_AlignsCellsToMaxHeightAndFitsAspect()
    {
        var options = new CollageOptions { Layout = CollageComposer.LayoutStackHorizontal, Padding = 8, Margin = 8, CellWidth = 100 };
        CollageLayout layout = CollageComposer.ComputeLayout([new Size(100, 50), new Size(100, 100)], options);

        Assert.Equal(100 + 8 + 100 + 16, layout.CanvasWidth);
        Assert.Equal(100 + 16, layout.CanvasHeight);
        Assert.Equal(new Rectangle(8, 8, 100, 100), layout.Cells[0]);
        Assert.Equal(new Rectangle(116, 8, 100, 100), layout.Cells[1]);
        // First image keeps 2:1 aspect and is centered vertically in the 100px high row.
        Assert.Equal(new Rectangle(8, 33, 100, 50), layout.ImageRects[0]);
        Assert.Equal(new Rectangle(116, 8, 100, 100), layout.ImageRects[1]);
    }

    [Fact]
    public void Fit_WideAndNarrow_PreservesAspectRatio()
    {
        var cell = new Rectangle(0, 0, 100, 100);
        Assert.Equal(new Rectangle(0, 25, 100, 50), CollageComposer.Fit(cell, new Size(200, 100)));
        Assert.Equal(new Rectangle(25, 0, 50, 100), CollageComposer.Fit(cell, new Size(50, 100)));
    }

    [Fact]
    public void ResolveColumns_AutomaticByCount()
    {
        Assert.Equal(1, CollageComposer.ResolveColumns(1, null));
        Assert.Equal(2, CollageComposer.ResolveColumns(2, null));
        Assert.Equal(2, CollageComposer.ResolveColumns(4, null));
        Assert.Equal(3, CollageComposer.ResolveColumns(6, null));
        Assert.Equal(4, CollageComposer.ResolveColumns(10, null));
        Assert.Equal(3, CollageComposer.ResolveColumns(10, 3));
    }

    [Fact]
    public void Compose_ProducesBitmapWithComputedSizeAndBackground()
    {
        var options = new CollageOptions
        {
            Layout = CollageComposer.LayoutGrid,
            Columns = 2,
            Padding = 6,
            Margin = 10,
            BackgroundColor = Color.FromArgb(255, 30, 30, 30)
        };
        var images = new List<Bitmap>();
        for (int i = 0; i < 4; i++)
        {
            var bmp = new Bitmap(100, 50);
            using (var g = Graphics.FromImage(bmp)) g.Clear(Color.White);
            images.Add(bmp);
        }
        try
        {
            using Bitmap composed = CollageComposer.Compose(images, options);
            Assert.Equal(2 * 100 + 6 + 20, composed.Width);
            Assert.Equal(2 * 50 + 6 + 20, composed.Height);
            Assert.Equal(Color.FromArgb(255, 30, 30, 30), composed.GetPixel(0, 0));
            Assert.Equal(Color.FromArgb(255, 255, 255, 255), composed.GetPixel(15, 15));
        }
        finally
        {
            foreach (Bitmap bmp in images) bmp.Dispose();
        }
    }

    [Fact]
    public void QrText_MigrationStorageAndLibraryFilter()
    {
        string dir = Path.Combine(Path.GetTempPath(), "psync-m20-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new HistoryStore(10, dir);
            byte[] png = ScreenCapture.ToPng(new Bitmap(16, 16));
            CaptureRecord record = store.Add(png, 16, 16, "Region", "t", "app");
            Assert.Equal("", record.QrText);

            store.SetQrText(record.Id, "https://exemplo.pt/qr-123");
            CaptureRecord? reloaded = store.GetById(record.Id);
            Assert.NotNull(reloaded);
            Assert.Equal("https://exemplo.pt/qr-123", reloaded.QrText);

            var matches = LibraryFilter.Apply([reloaded], "QR-123");
            Assert.Single(matches);

            // Re-open to confirm the qr_text column survives a fresh initialization (idempotent migration).
            var reopened = new HistoryStore(10, dir);
            Assert.Equal("https://exemplo.pt/qr-123", reopened.GetById(record.Id)?.QrText);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
