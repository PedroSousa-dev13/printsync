using System.Globalization;
using System.IO;
using System.Xml.Linq;
using PrintSync.Services.Destinations;
using PrintSync.Services.Integrations.Com;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Integrations.Office;

public sealed record FitRect(double Left, double Top, double Width, double Height);

/// <summary>
/// Pure geometry, layout and XML helpers for the five Office destinations (M16.4),
/// plus late-binding COM implementations executed via <see cref="StaRunner"/>.
/// No Office PIAs are bundled; all Office constants below are verified from Microsoft docs.
/// </summary>
public static class OfficeExportService
{
    public const int MsoTrue = -1;
    public const int MsoFalse = 0;
    public const int WdCollapseEnd = 0;
    public const int OlMailItem = 0;
    public const int OlDiscard = 1;

    /// <summary>Verified PpSlideLayout values (learn.microsoft.com/en-us/office/vba/api/powerpoint.ppslidelayout).</summary>
    public static readonly IReadOnlyDictionary<string, int> SlideLayouts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["ppLayoutBlank"] = 12,
        ["ppLayoutPictureWithCaption"] = 36,
        ["ppLayoutContentWithCaption"] = 35,
        ["ppLayoutLargeObject"] = 15,
        ["ppLayoutTitleOnly"] = 11,
        ["ppLayoutTitle"] = 1,
        ["ppLayoutText"] = 2
    };

    public static int ResolveSlideLayout(string? name) =>
        !string.IsNullOrWhiteSpace(name) && SlideLayouts.TryGetValue(name.Trim(), out int value)
            ? value : SlideLayouts["ppLayoutBlank"];

    /// <summary>0 = use active document; -1 = create a new document.</summary>
    public static int ChooseTargetIndex(string? target, int openCount) =>
        string.Equals(target, "active", StringComparison.OrdinalIgnoreCase) && openCount > 0 ? 0 : -1;

    /// <summary>Aspect-preserving fit, centered within an available rectangle (points).</summary>
    public static FitRect ComputeFitRect(double imageWidth, double imageHeight,
        double availX, double availY, double availWidth, double availHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || availWidth <= 0 || availHeight <= 0)
            return new FitRect(availX, availY, 0, 0);
        double scale = Math.Min(availWidth / imageWidth, availHeight / imageHeight);
        double w = imageWidth * scale, h = imageHeight * scale;
        return new FitRect(availX + (availWidth - w) / 2, availY + (availHeight - h) / 2, w, h);
    }

    // ----- OneNote XML helpers (dynamic namespace, every descendant in the same namespace) -----

    public static OneNoteHierarchy ParseHierarchy(string xml)
    {
        var doc = XDocument.Parse(xml);
        XNamespace ns = doc.Root?.Name.NamespaceName ?? "";
        string Recycle(XElement e) => (string?)e.Attribute("isInRecycleBin") ?? "";

        var notebooks = new List<OneNoteNode>();
        foreach (XElement nb in doc.Descendants(ns + "Notebook"))
        {
            if (string.Equals(Recycle(nb), "true", StringComparison.OrdinalIgnoreCase)) continue;
            var sections = new List<OneNoteNode>();
            foreach (XElement sec in nb.Elements(ns + "Section"))
            {
                if (string.Equals(Recycle(sec), "true", StringComparison.OrdinalIgnoreCase)) continue;
                var pages = new List<OneNoteNode>();
                foreach (XElement page in sec.Elements(ns + "Page"))
                {
                    if (string.Equals(Recycle(page), "true", StringComparison.OrdinalIgnoreCase)) continue;
                    pages.Add(new OneNoteNode((string?)page.Attribute("ID") ?? "", (string?)page.Attribute("name") ?? ""));
                }
                sections.Add(new OneNoteNode((string?)sec.Attribute("ID") ?? "", (string?)sec.Attribute("name") ?? "", pages));
            }
            notebooks.Add(new OneNoteNode((string?)nb.Attribute("ID") ?? "", (string?)nb.Attribute("name") ?? "", sections));
        }
        return new OneNoteHierarchy(ns, notebooks);
    }

    public static string BuildNewPageXml(XNamespace ns, string sectionId, string title, string pageId = "")
    {
        var page = new XElement(ns + "Page",
            new XAttribute("ID", pageId),
            new XAttribute("name", title),
            new XElement(ns + "Title",
                new XElement(ns + "OE",
                    new XElement(ns + "T", title))));
        // OneNote CreateNewPage requires Section ID on the root; caller passes it via sectionId attribute.
        page.SetAttributeValue("sectionID", sectionId);
        return new XDocument(page).ToString(SaveOptions.DisableFormatting);
    }

    public static string BuildImagePageXml(XNamespace ns, string pageId, byte[] png, double widthPt, double heightPt,
        string? title = null)
    {
        var page = new XElement(ns + "Page", new XAttribute("ID", pageId));
        if (!string.IsNullOrWhiteSpace(title))
            page.Add(new XElement(ns + "Title", new XElement(ns + "OE", new XElement(ns + "T", title))));
        page.Add(new XElement(ns + "Image",
            new XAttribute("format", "png"),
            new XElement(ns + "Position",
                new XElement(ns + "X", "40"),
                new XElement(ns + "Y", "120")),
            new XElement(ns + "Size",
                new XAttribute("width", widthPt.ToString("0.##", CultureInfo.InvariantCulture)),
                new XAttribute("height", heightPt.ToString("0.##", CultureInfo.InvariantCulture)),
                new XAttribute("isSetByUser", "true")),
            new XElement(ns + "Data", Convert.ToBase64String(png))));
        return new XDocument(page).ToString(SaveOptions.DisableFormatting);
    }

    public static string BuildNewPageWithImageXml(XNamespace ns, string sectionId, string title, byte[] png,
        double widthPt, double heightPt)
    {
        var page = new XElement(ns + "Page",
            new XAttribute("ID", "{NewPage}"),
            new XAttribute("name", title),
            new XAttribute("sectionID", sectionId),
            new XElement(ns + "Title", new XElement(ns + "OE", new XElement(ns + "T", title))),
            new XElement(ns + "Image",
                new XAttribute("format", "png"),
                new XElement(ns + "Position", new XElement(ns + "X", "40"), new XElement(ns + "Y", "120")),
                new XElement(ns + "Size",
                    new XAttribute("width", widthPt.ToString("0.##", CultureInfo.InvariantCulture)),
                    new XAttribute("height", heightPt.ToString("0.##", CultureInfo.InvariantCulture)),
                    new XAttribute("isSetByUser", "true")),
                new XElement(ns + "Data", Convert.ToBase64String(png))));
        return new XDocument(page).ToString(SaveOptions.DisableFormatting);
    }

    // ----- COM implementations (called inside StaRunner) -----

    public static void ExportToWord(string tempPng, ExportContext ctx, AppSettings settings)
    {
        dynamic app = ComAppFactory.GetOrCreate("Word.Application");
        int target = ChooseTargetIndex(settings.OfficeTargetDocument, (int)app.Documents.Count);
        dynamic doc = target == 0 ? app.ActiveDocument : app.Documents.Add();
        dynamic range = doc.Content;
        range.Collapse(WdCollapseEnd);
        range.InsertParagraphAfter();
        double usableWidth = Math.Max(72, (double)doc.PageSetup.PageWidth - (double)doc.PageSetup.LeftMargin - (double)doc.PageSetup.RightMargin);
        double usableHeight = Math.Max(72, (double)doc.PageSetup.PageHeight - (double)doc.PageSetup.TopMargin - (double)doc.PageSetup.BottomMargin);
        FitRect fit = ComputeFitRect(ctx.Width, ctx.Height, 0, 0, usableWidth, usableHeight);
        dynamic shape = range.InlineShapes.AddPicture(tempPng, MsoFalse, MsoTrue);
        if (settings.OfficeWordLockAspectRatio)
        {
            shape.LockAspectRatio = MsoTrue;
            if (fit.Width > 0) shape.Width = fit.Width;
        }
        doc.Activate();
    }

    public static void ExportToExcel(string tempPng, ExportContext ctx, AppSettings settings)
    {
        dynamic app = ComAppFactory.GetOrCreate("Excel.Application");
        int target = ChooseTargetIndex(settings.OfficeTargetDocument, (int)app.Workbooks.Count);
        dynamic wb = target == 0 ? app.ActiveWorkbook : app.Workbooks.Add();
        dynamic ws = wb.ActiveSheet;
        dynamic range = ws.Range["A1"];
        double left = (double)range.Left, top = (double)range.Top;
        dynamic shape = ws.Shapes.AddPicture(tempPng, MsoFalse, MsoTrue, left, top, -1, -1);
        if ((double)shape.Width > 1000)
        {
            double ratio = 1000.0 / (double)shape.Width;
            shape.Width = 1000;
            shape.Height = (double)shape.Height * ratio;
        }
    }

    public static void ExportToPowerPoint(string tempPng, ExportContext ctx, AppSettings settings)
    {
        dynamic app = ComAppFactory.GetOrCreate("PowerPoint.Application");
        int target = ChooseTargetIndex(settings.OfficeTargetDocument, (int)app.Presentations.Count);
        dynamic pres = target == 0 ? app.ActivePresentation : app.Presentations.Add();
        int layout = ResolveSlideLayout(settings.OfficePowerpointSlideLayout);
        dynamic slide = pres.Slides.Add(pres.Slides.Count + 1, layout);
        double slideW = (double)pres.PageSetup.SlideWidth, slideH = (double)pres.PageSetup.SlideHeight;
        FitRect fit = ComputeFitRect(ctx.Width, ctx.Height, 24, 24, Math.Max(72, slideW - 48), Math.Max(72, slideH - 48));
        dynamic shape = slide.Shapes.AddPicture(tempPng, MsoFalse, MsoTrue, fit.Left, fit.Top, fit.Width, fit.Height);
        if (settings.OfficePowerpointLockAspectRatio) shape.LockAspectRatio = MsoTrue;
        // Best-effort caption placeholder fill.
        try
        {
            foreach (dynamic s in slide.Shapes)
            {
                try
                {
                    if ((int)s.Type != 14) continue; // msoPlaceholder
                    int ph = (int)s.PlaceholderFormat.Type;
                    if (ph is 1 or 2 or 3 && s.HasTextFrame == MsoTrue)
                        s.TextFrame.TextRange.Text = ctx.Title ?? "";
                }
                catch { /* layout has no caption placeholder */ }
            }
        }
        catch { /* ignore caption errors */ }
    }

    public static void ExportToOutlook(string tempPng, ExportContext ctx, AppSettings settings)
    {
        dynamic app = ComAppFactory.GetOrCreate("Outlook.Application", makeVisible: false);
        try
        {
            if (settings.OfficeOutlookAllowExportInMeetings)
            {
                try
                {
                    object? inspectorObj = app.ActiveInspector();
                    if (inspectorObj is null) throw new InvalidOperationException(Localizer.Instance.Get("Error_OfficeNoActiveInspector"));
                    dynamic inspector = inspectorObj;
                    object? itemObj = inspector.CurrentItem;
                    if (itemObj is null) throw new InvalidOperationException(Localizer.Instance.Get("Error_OfficeNoActiveItem"));
                    dynamic item = itemObj;
                    string? messageClass = (string?)item.MessageClass;
                    if (messageClass is not null && messageClass.StartsWith("IPM.Appointment", StringComparison.OrdinalIgnoreCase))
                    {
                        dynamic wordDoc = inspector.WordEditor;
                        dynamic range = wordDoc.Content;
                        range.Collapse(WdCollapseEnd);
                        range.InlineShapes.AddPicture(tempPng, MsoFalse, MsoTrue);
                        item.Save();
                        return;
                    }
                }
                catch { /* no active meeting inspector */ }
            }

            dynamic mail = app.CreateItem(OlMailItem);
            string subject = FilenameTemplate.Expand(settings.OfficeEmailSubjectPattern,
                new FilenameContext { Now = DateTime.Now, Title = ctx.Title, AppName = ctx.AppName, Mode = ctx.Mode,
                    Width = ctx.Width, Height = ctx.Height, Counter = settings.FilenameCounter },
                settings.TitleFixRules, settings.CleanWindowTitles);
            mail.Subject = subject;
            string to = settings.OfficeEmailTo;
            if (!string.IsNullOrWhiteSpace(to)) mail.To = to;
            if (!string.IsNullOrWhiteSpace(settings.OfficeEmailCc)) mail.CC = settings.OfficeEmailCc;
            if (!string.IsNullOrWhiteSpace(settings.OfficeEmailBcc)) mail.BCC = settings.OfficeEmailBcc;

            if (string.Equals(settings.OfficeOutlookEmailFormat, "Text", StringComparison.OrdinalIgnoreCase))
            {
                mail.Attachments.Add(tempPng);
            }
            else
            {
                bool inline = false;
                try
                {
                    dynamic inspector = mail.GetInspector;
                    inspector.Activate();
                    dynamic wordDoc = inspector.WordEditor;
                    dynamic range = wordDoc.Content;
                    range.Collapse(WdCollapseEnd);
                    range.InlineShapes.AddPicture(tempPng, MsoFalse, MsoTrue);
                    inline = true;
                }
                catch { /* WordEditor unavailable — fall back to attachment */ }
                if (!inline) mail.Attachments.Add(tempPng);
            }
            mail.Display(false); // Never send automatically.
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(Localizer.Instance.Get("Office_OutlookError") + " " + ex.Message, ex);
        }
    }

    public static void ExportToOneNote(string tempPng, ExportContext ctx, AppSettings settings,
        string? sectionId = null, string? pageId = null, bool newPage = true)
    {
        dynamic app = ComAppFactory.GetOrCreate("OneNote.Application", makeVisible: false);
        string hierarchyXml = app.GetHierarchy("", 3); // hsPages
        OneNoteHierarchy hierarchy = ParseHierarchy(hierarchyXml);
        string targetSection = sectionId
            ?? hierarchy.Notebooks.SelectMany(n => n.Children).FirstOrDefault()?.Id
            ?? throw new InvalidOperationException(Localizer.Instance.Get("Error_OfficeNoOneNoteSection"));
        byte[] png = File.ReadAllBytes(tempPng);
        double widthPt = Math.Min(700, ctx.Width * 0.75);
        double heightPt = widthPt * ctx.Height / Math.Max(1, ctx.Width);
        string xml = newPage || string.IsNullOrWhiteSpace(pageId)
            ? BuildNewPageWithImageXml(hierarchy.Namespace, targetSection, ctx.Title, png, widthPt, heightPt)
            : BuildImagePageXml(hierarchy.Namespace, pageId!, png, widthPt, heightPt, ctx.Title);
        app.UpdatePageContent(xml);
    }
}

public sealed record OneNoteNode(string Id, string Name, IReadOnlyList<OneNoteNode> Children)
{
    public OneNoteNode(string id, string name) : this(id, name, []) { }
}

public sealed record OneNoteHierarchy(XNamespace Namespace, IReadOnlyList<OneNoteNode> Notebooks);

