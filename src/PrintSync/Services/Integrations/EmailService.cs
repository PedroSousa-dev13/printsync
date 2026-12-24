using System.IO;
using System.Runtime.InteropServices;
using PrintSync.Services.Destinations;
using PrintSync.Services.Integrations.Com;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Integrations;

public sealed record EmailOutcome(bool Success, bool Cancelled, string Message);

/// <summary>
/// M15.3 Email destination: Outlook late-bound COM on a dedicated STA thread (HTML inline image via WordEditor,
/// attachment fallback for plain text) with Simple MAPI (MAPISendMailW) fallback. Never sends automatically.
/// </summary>
public sealed class EmailService
{
    public const uint MAPI_LOGON_UI = 0x00000001;
    public const uint MAPI_DIALOG = 0x00000008;
    public const uint MAPI_TO = 1;
    public const uint MAPI_CC = 2;
    public const uint MAPI_BCC = 3;

    public static bool IsOutlookAvailable()
    {
        try { return ComAppFactory.IsProgIdAvailable("Outlook.Application"); }
        catch { return false; }
    }

    public static bool IsAvailable(AppSettings settings)
    {
        if (!OperatingSystem.IsWindows()) return false;
        string method = AppSettings.NormalizeEmailMethod(settings.EmailMethod);
        if (method == "mapi") return true;
        return IsOutlookAvailable();
    }

    /// <summary>Parses recipients separated by ';' or ',' (or newlines), trimming and de-duplicating.</summary>
    public static List<string> ParseRecipients(string? raw)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return result;
        foreach (string part in raw.Split(new[] { ';', ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = part.Trim();
            if (trimmed.Length == 0 || result.Contains(trimmed, StringComparer.OrdinalIgnoreCase)) continue;
            result.Add(trimmed);
            if (result.Count >= 100) break;
        }
        return result;
    }

    /// <summary>Pure mapping of Simple MAPI return codes (from mapi.h) to friendly messages.</summary>
    public static (bool Success, bool Cancelled, string Message) DescribeMapiResult(int code) => code switch
    {
        0 => (true, false, ""),
        1 => (false, true, Localizer.Instance.Get("Email_Cancelled")),
        2 => (false, false, Localizer.Instance.Get("Email_MapiFailure")),
        3 => (false, false, Localizer.Instance.Get("Email_MapiLogon")),
        4 => (false, false, Localizer.Instance.Get("Email_MapiDiskFull")),
        5 => (false, false, Localizer.Instance.Get("Email_MapiMemory")),
        6 => (false, false, Localizer.Instance.Get("Email_MapiAccessDenied")),
        14 => (false, false, Localizer.Instance.Get("Email_MapiUnknownRecipient")),
        18 => (false, false, Localizer.Instance.Get("Email_MapiTooLarge")),
        25 => (false, false, Localizer.Instance.Get("Email_MapiInvalidRecipients")),
        _ => (false, false, Localizer.Instance.Format("Email_MapiGeneric", code))
    };

    public static string BuildSubject(string pattern, ExportContext ctx, AppSettings settings) =>
        string.IsNullOrWhiteSpace(pattern)
            ? (ctx.Title ?? "")
            : FilenameTemplate.Expand(pattern, new FilenameContext
            {
                Now = DateTime.Now,
                Title = ctx.Title ?? "",
                AppName = ctx.AppName ?? "",
                Mode = ctx.Mode ?? "",
                Width = ctx.Width,
                Height = ctx.Height,
                Counter = Math.Max(1, settings.FilenameCounter)
            }, settings.TitleFixRules, settings.CleanWindowTitles, forFileName: false);

    public async Task<EmailOutcome> SendAsync(ExportContext ctx, AppSettings settings, CancellationToken ct = default)
    {
        string dir = Path.Combine(Path.GetTempPath(), "PrintSync", "Email");
        Directory.CreateDirectory(dir);
        WindowsShareService.CleanOldTempFiles(dir);
        string tempPng = Path.Combine(dir, $"mail-{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(tempPng, ctx.PngBytes, ct);

        string method = AppSettings.NormalizeEmailMethod(settings.EmailMethod);
        bool tryOutlook = method == "outlook" && settings.PreferOutlookForEmail && IsOutlookAvailable();
        bool useMapi = method == "mapi" || !tryOutlook;

        try
        {
            if (tryOutlook)
            {
                try
                {
                    EmailOutcome outcome = await StaRunner.RunAsync(() => ComposeOutlook(tempPng, ctx, settings));
                    return outcome;
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Outlook email composition failed; falling back to Simple MAPI: " + ex.Message);
                    useMapi = true;
                }
            }

            if (useMapi)
            {
                EmailOutcome outcome = await StaRunner.RunAsync(() => SendViaMapi(tempPng, ctx, settings));
                if (!outcome.Success) AppLog.Warn($"Simple MAPI email returned failure: {outcome.Message}");
                return outcome;
            }

            return new EmailOutcome(false, false, Localizer.Instance.Get("Email_NoMethod"));
        }
        finally
        {
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(TimeSpan.FromSeconds(10)); if (File.Exists(tempPng)) File.Delete(tempPng); } catch { }
            });
        }
    }

    private static EmailOutcome ComposeOutlook(string tempPng, ExportContext ctx, AppSettings settings)
    {
        dynamic app = ComAppFactory.GetOrCreate("Outlook.Application", makeVisible: false);
        try
        {
            dynamic mail = app.CreateItem(0); // olMailItem
            mail.Subject = BuildSubject(settings.EmailSubjectPattern, ctx, settings);
            string to = string.Join("; ", ParseRecipients(settings.MailTo));
            string cc = string.Join("; ", ParseRecipients(settings.MailCc));
            string bcc = string.Join("; ", ParseRecipients(settings.MailBcc));
            if (to.Length > 0) mail.To = to;
            if (cc.Length > 0) mail.CC = cc;
            if (bcc.Length > 0) mail.BCC = bcc;

            if (string.Equals(settings.MailFormat, "Text", StringComparison.OrdinalIgnoreCase))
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
                    range.Collapse(0); // wdCollapseEnd
                    range.InlineShapes.AddPicture(tempPng, false, true);
                    inline = true;
                }
                catch (Exception ex) { AppLog.Warn("Outlook inline WordEditor insert failed, attaching file: " + ex.Message); }
                if (!inline) mail.Attachments.Add(tempPng);
            }
            mail.Display(false); // Never mail.Send()
            return new EmailOutcome(true, false, Localizer.Instance.Get("Email_Composed"));
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(Localizer.Instance.Get("Email_OutlookError") + " " + ex.Message, ex);
        }
    }

    // ----- Simple MAPI (mapi32.dll, MAPISendMailW) -----

    [StructLayout(LayoutKind.Sequential)]
    private struct MapiRecipDescW
    {
        public uint ulReserved;
        public uint ulRecipClass;
        public IntPtr lpszName;
        public IntPtr lpszAddress;
        public uint ulEIDSize;
        public IntPtr lpEntryID;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MapiFileDescW
    {
        public uint ulReserved;
        public uint flFlags;
        public uint nPosition;
        public IntPtr lpszPathName;
        public IntPtr lpszFileName;
        public IntPtr lpFileType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MapiMessageW
    {
        public uint ulReserved;
        public IntPtr lpszSubject;
        public IntPtr lpszNoteText;
        public IntPtr lpszMessageType;
        public IntPtr lpszDateReceived;
        public IntPtr lpszConversationID;
        public uint flFlags;
        public IntPtr lpOriginator;
        public uint nRecipCount;
        public IntPtr lpRecips;
        public uint nFileCount;
        public IntPtr lpFiles;
    }

    [DllImport("mapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MAPISendMailW(IntPtr lhSession, IntPtr ulUIParam, ref MapiMessageW lpMessage, uint flFlags, uint ulReserved);

    public static EmailOutcome SendViaMapi(string tempPng, ExportContext ctx, AppSettings settings)
    {
        var recipients = new List<(string Name, uint Type)>();
        foreach (string r in ParseRecipients(settings.MailTo)) recipients.Add((r, MAPI_TO));
        foreach (string r in ParseRecipients(settings.MailCc)) recipients.Add((r, MAPI_CC));
        foreach (string r in ParseRecipients(settings.MailBcc)) recipients.Add((r, MAPI_BCC));

        int recipSize = Marshal.SizeOf<MapiRecipDescW>();
        IntPtr recipBlock = IntPtr.Zero;
        var allocatedStrings = new List<IntPtr>();
        IntPtr subj = IntPtr.Zero, note = IntPtr.Zero, filePath = IntPtr.Zero, fileName = IntPtr.Zero;

        try
        {
            subj = StringAlloc(BuildSubject(settings.EmailSubjectPattern, ctx, settings));
            note = StringAlloc(" ");
            filePath = StringAlloc(tempPng);
            fileName = StringAlloc(Path.GetFileName(tempPng));

            if (recipients.Count > 0)
            {
                recipBlock = Marshal.AllocCoTaskMem(recipSize * recipients.Count);
                for (int i = 0; i < recipients.Count; i++)
                {
                    IntPtr namePtr = StringAlloc(recipients[i].Name);
                    allocatedStrings.Add(namePtr);
                    var desc = new MapiRecipDescW { ulRecipClass = recipients[i].Type, lpszName = namePtr };
                    Marshal.StructureToPtr(desc, IntPtr.Add(recipBlock, i * recipSize), false);
                }
            }

            IntPtr fileBlock = Marshal.AllocCoTaskMem(Marshal.SizeOf<MapiFileDescW>());
            try
            {
                var fd = new MapiFileDescW { nPosition = 0xFFFFFFFF, lpszPathName = filePath, lpszFileName = fileName };
                Marshal.StructureToPtr(fd, fileBlock, false);

                var msg = new MapiMessageW
                {
                    lpszSubject = subj,
                    lpszNoteText = note,
                    nRecipCount = (uint)recipients.Count,
                    lpRecips = recipBlock,
                    nFileCount = 1,
                    lpFiles = fileBlock
                };
                uint rc = MAPISendMailW(IntPtr.Zero, IntPtr.Zero, ref msg, MAPI_DIALOG | MAPI_LOGON_UI, 0);
                var mapped = DescribeMapiResult((int)rc);
                return new EmailOutcome(mapped.Success, mapped.Cancelled, mapped.Message);
            }
            finally { Marshal.FreeCoTaskMem(fileBlock); }
        }
        catch (Exception ex)
        {
            return new EmailOutcome(false, false, Localizer.Instance.Format("Email_MapiException", ex.Message));
        }
        finally
        {
            foreach (IntPtr p in allocatedStrings) Marshal.FreeCoTaskMem(p);
            if (recipBlock != IntPtr.Zero) Marshal.FreeCoTaskMem(recipBlock);
            Free(subj); Free(note); Free(filePath); Free(fileName);
        }
    }

    private static IntPtr StringAlloc(string text)
    {
        IntPtr p = Marshal.StringToCoTaskMemUni(text);
        return p;
    }

    private static void Free(IntPtr p) { if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p); }
}
