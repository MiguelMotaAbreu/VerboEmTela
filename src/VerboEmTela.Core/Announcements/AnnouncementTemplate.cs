using System.Text.RegularExpressions;

namespace VerboEmTela.Core.Announcements;

public sealed class AnnouncementTemplate
{
    private const string IdentityToken = "{identificação}";
    private const string DestinationToken = "{destino}";
    private static readonly Regex Tokens = new(@"\{identificação\}|\{destino\}\.?");
    private readonly string _template;

    public AnnouncementTemplate(string template)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(template);
        var literals = Tokens.Replace(template, string.Empty);
        if (!template.Contains(IdentityToken, StringComparison.Ordinal) ||
            !template.Contains(DestinationToken, StringComparison.Ordinal) ||
            literals.AsSpan().IndexOfAny('{', '}') >= 0 ||
            template.Any(char.IsControl))
        {
            throw new ArgumentException(
                "The template must include identification and destination and use only supported placeholders.",
                nameof(template));
        }

        _template = template.Trim();
    }

    internal string Format(string identity, string destination)
    {
        return Tokens.Replace(_template, match => match.Value switch
        {
            IdentityToken => identity,
            DestinationToken => destination,
            _ => destination.EndsWith('.') ? destination : destination + ".",
        });
    }
}
