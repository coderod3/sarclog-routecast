using System.Net;
using System.Text;

namespace RouteCast.Api.Accounts;

public sealed record MailContent(string Subject, string Title, string Text, string Action, Uri Link, string Reason)
{
    public string? Greeting { get; init; }
    public (string Name, string Value)[] Facts { get; init; } = [];
    public string? Note { get; init; }

    public string Plain()
    {
        var text = new StringBuilder();
        if (Greeting != null) text.Append(Greeting).Append("\n\n");
        text.Append(Title).Append("\n\n").Append(Text).Append("\n\n");
        foreach (var (name, value) in Facts) text.Append(name).Append(": ").Append(value).Append('\n');
        if (Facts.Length > 0) text.Append('\n');
        text.Append(Action).Append(":\n").Append(Link.AbsoluteUri).Append("\n\n");
        if (Note != null) text.Append(Note).Append("\n\n");
        return text.Append("RouteCast\nRisco climático em rotas de carga\n").Append(Reason).Append('\n').ToString();
    }

    public string Html()
    {
        static string E(string value) => WebUtility.HtmlEncode(value);
        const string font = "font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif;";
        var facts = Facts.Length == 0 ? "" : $"""
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="margin:0 0 26px;background:#f2f4fa;border-radius:10px">
            {string.Concat(Facts.Select((f, i) => $"""
            <tr><td style="{font}padding:{(i == 0 ? 16 : 6)}px 8px {(i == Facts.Length - 1 ? 16 : 6)}px 20px;font-size:14px;color:#596380;white-space:nowrap;vertical-align:top" width="30%">{E(f.Name)}</td>
            <td style="{font}padding:{(i == 0 ? 16 : 6)}px 20px {(i == Facts.Length - 1 ? 16 : 6)}px 8px;font-size:15px;color:#1b2238;font-weight:600">{E(f.Value)}</td></tr>
            """))}
            </table>
            """;
        return $"""
            <!doctype html>
            <html lang="pt-BR">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>{E(Subject)}</title></head>
            <body style="margin:0;padding:0;background:#f2f4fa">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f2f4fa"><tr><td align="center" style="padding:28px 12px">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:560px;background:#ffffff;border-radius:14px;overflow:hidden">
            <tr><td style="{font}background:#17254d;padding:20px 32px;font-size:21px;font-weight:700;color:#ffffff"><span style="color:#f0b429">&#9670;</span>&nbsp; RouteCast</td></tr>
            <tr><td style="padding:32px 32px 10px">
            {(Greeting == null ? "" : $"<p style=\"{font}margin:0 0 10px;font-size:16px;line-height:1.5;color:#596380\">{E(Greeting)}</p>")}
            <h1 style="{font}margin:0 0 12px;font-size:25px;line-height:1.25;font-weight:700;color:#1b2238">{E(Title)}</h1>
            <p style="{font}margin:0 0 24px;font-size:16px;line-height:1.55;color:#1b2238">{E(Text)}</p>
            {facts}
            <table role="presentation" cellpadding="0" cellspacing="0" style="margin:0 0 26px"><tr><td style="background:#2453c6;border-radius:10px">
            <a href="{E(Link.AbsoluteUri)}" style="{font}display:inline-block;padding:14px 26px;font-size:16px;font-weight:600;color:#ffffff;text-decoration:none">{E(Action)}</a></td></tr></table>
            {(Note == null ? "" : $"<p style=\"{font}margin:0 0 22px;font-size:14px;line-height:1.5;color:#596380\">{E(Note)}</p>")}
            </td></tr>
            <tr><td style="padding:20px 32px 26px;border-top:1px solid #dbe0ee">
            <p style="{font}margin:0;font-size:13px;line-height:1.55;color:#596380">{E(Reason)}<br>RouteCast, risco climático em rotas de carga.</p></td></tr>
            </table></td></tr></table>
            </body>
            </html>
            """;
    }
}
