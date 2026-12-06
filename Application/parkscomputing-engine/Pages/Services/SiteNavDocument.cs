using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using ParksComputing.XferLang;
using ParksComputing.XferLang.Serialization;
using ParksComputing.XferLang.Syntax;

namespace ParksComputing.Engine.Pages.Services;

/// <summary>One entry of a list in the site's navigation, as the Menu page shows it.</summary>
public sealed record SiteNavEntry(int Index, string? Slug, string? Title, string? Url, bool HasList);

/// <summary>A list the Menu page can change: the top list ("top"), or the
/// list inside one of its entries ("in-" and that entry's index).</summary>
public sealed record SiteNavList(string Key, string Title, bool Feed, IReadOnlyList<SiteNavEntry> Entries);

/// <summary>
/// sitenav.xfer as the Menu page changes it (Pages/SiteAdmin/Menu.cshtml):
/// the root's nav list and the list inside any of its entries. An entry can
/// be moved, renamed, removed or added, and nothing else in the file is
/// touched. The file's text is cut and joined at the places XferLang's
/// lossless tree gives for each list and entry, so the root's name,
/// description and picture, the llms groups, the comments and the spacing
/// stay byte for byte as they were.
///
/// Each change returns the whole new text, or null when it cannot be made.
/// A change is returned only after the new text has been read again and
/// found to say what was asked, so a save can never write a file the site
/// cannot read.
/// </summary>
public sealed class SiteNavDocument {
    public const string Top = "top";
    public const int MaxTitle = 80;

    private readonly byte[] _bytes;
    private readonly NavNode _root;
    private readonly Dictionary<string, XferSequenceNode> _nodes = new(StringComparer.Ordinal);
    private readonly List<SiteNavList> _lists = new();

    public IReadOnlyList<SiteNavList> Lists => _lists;

    private SiteNavDocument(byte[] bytes, NavNode root) { _bytes = bytes; _root = root; }

    /// <summary>Every page the navigation has an entry for, at any depth.</summary>
    public IReadOnlySet<string> Slugs() {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(NavNode n) {
            if (!string.IsNullOrWhiteSpace(n.Slug)) { set.Add(n.Slug!); }
            foreach (var c in n.Nav ?? Array.Empty<NavNode>()) { Walk(c); }
        }
        Walk(_root);
        return set;
    }

    /// <summary>Reads the file, or returns null when it has an error or its
    /// lists hold something this class does not change (an entry that is not
    /// an object, an annotation on an entry), which the Editor still can.</summary>
    public static SiteNavDocument? Read(string text) {
        var parsed = XferDocument.Parse(text ?? "");
        if (!parsed.Ok || parsed.Tree.Root is not XferObjectNode rootNode) { return null; }
        NavNode? root;
        try { root = XferSerializer.Deserialize<NavNode>(text ?? ""); }
        catch (Exception) { return null; }
        if (root is null) { return null; }

        var doc = new SiteNavDocument(Encoding.UTF8.GetBytes(parsed.Tree.Text), root);
        if (ValueOf(rootNode, "nav") is not XferSequenceNode top || !Plain(top)) { return null; }
        var entries = root.Nav ?? Array.Empty<NavNode>();
        if (entries.Length != top.Items.Count) { return null; }
        doc._nodes[Top] = top;
        doc._lists.Add(new SiteNavList(Top, "", false, EntriesOf(entries)));
        for (int i = 0; i < entries.Length; i++) {
            if (ValueOf((XferObjectNode)top.Items[i], "nav") is not { } inner) { continue; }
            var kids = entries[i].Nav ?? Array.Empty<NavNode>();
            if (inner is not XferSequenceNode list || !Plain(list) || kids.Length != list.Items.Count) { return null; }
            var key = "in-" + i;
            doc._nodes[key] = list;
            doc._lists.Add(new SiteNavList(key, entries[i].Title ?? entries[i].Slug ?? "", entries[i].Feed, EntriesOf(kids)));
        }
        return doc;
    }

    private static IReadOnlyList<SiteNavEntry> EntriesOf(NavNode[] nodes) =>
        nodes.Select((n, i) => new SiteNavEntry(i, n.Slug, n.Title, n.Url, n.Nav is { Length: > 0 })).ToList();

    /// <summary>A list this class changes: closed, and each item a closed
    /// object with no annotation before it.</summary>
    private static bool Plain(XferSequenceNode list) =>
        list.Close is not null && list.Annotations.Count == 0 &&
        list.Items.All(item => item is XferObjectNode { Close: not null } o && o.Annotations.Count == 0);

    private static string NameOf(XferToken key) => key.Content ?? key.Text;

    private static XferPairNode? PairOf(XferObjectNode o, string name) =>
        o.Pairs.FirstOrDefault(p => p.Key is { } k && string.Equals(NameOf(k), name, StringComparison.Ordinal));

    private static XferNode? ValueOf(XferObjectNode o, string name) => PairOf(o, name)?.Value;

    private static int EndOf(XferToken t) => t.Offset + t.Length;

    /* === The file's text in pieces ====================================== */

    /// <summary>A list's items as pieces of the file: each from the end of
    /// the item before it (or of the opening bracket) to its own end, so an
    /// item takes the space and any comment before it wherever it goes.</summary>
    private List<byte[]> Pieces(XferSequenceNode list) {
        var pieces = new List<byte[]>();
        int from = EndOf(list.Open);
        foreach (var item in list.Items) {
            int to = EndOf(((XferObjectNode)item).Close!.Value);
            pieces.Add(_bytes[from..to]);
            from = to;
        }
        return pieces;
    }

    private string Join(XferSequenceNode list, IEnumerable<byte[]> pieces) {
        int open = EndOf(list.Open);
        int rest = list.Items.Count > 0 ? EndOf(((XferObjectNode)list.Items[^1]).Close!.Value) : open;
        var all = new List<byte>(_bytes.Length + 64);
        all.AddRange(_bytes[..open]);
        foreach (var p in pieces) { all.AddRange(p); }
        all.AddRange(_bytes[rest..]);
        return Encoding.UTF8.GetString(all.ToArray());
    }

    private string Splice(int from, int to, string text) {
        var all = new List<byte>(_bytes.Length + 64);
        all.AddRange(_bytes[..from]);
        all.AddRange(Encoding.UTF8.GetBytes(text));
        all.AddRange(_bytes[to..]);
        return Encoding.UTF8.GetString(all.ToArray());
    }

    /// <summary>A string as XferLang writes it. The canonical form of a value
    /// ends with a line break, which a value inside a line does not want.</summary>
    /// <summary>A string as XferLang writes it. The canonical form of a value
    /// ends with a line break, which a value inside a line does not want.</summary>
    private static string Quote(string s) => XferWriter.Canonical(new XferString(s)).TrimEnd('\r', '\n');

    private bool Find(string list, int index, out XferSequenceNode node, out SiteNavList shown) {
        shown = _lists.FirstOrDefault(l => l.Key == list)!;
        if (shown is null || !_nodes.TryGetValue(list, out node!) || index < 0 || index >= node.Items.Count) { node = null!; return false; }
        return true;
    }

    /// <summary>The new text, if reading it again gives the list the entries
    /// expected, each a slug and a title in order; else null.</summary>
    private static string? Checked(string text, string list, IEnumerable<(string? Slug, string? Title)> expected) {
        var again = Read(text);
        var got = again?.Lists.FirstOrDefault(l => l.Key == list);
        if (got is null) { return null; }
        return got.Entries.Select(e => (e.Slug, e.Title)).SequenceEqual(expected) ? text : null;
    }

    private static IEnumerable<(string? Slug, string? Title)> Pairs(SiteNavList l) => l.Entries.Select(e => (e.Slug, e.Title));

    /* === The changes ==================================================== */

    /// <summary>Moves an entry up (by -1) or down (by 1) in its list.</summary>
    public string? Move(string list, int index, int by) {
        if ((by != 1 && by != -1) || !Find(list, index, out var node, out var shown)) { return null; }
        int other = index + by;
        if (other < 0 || other >= node.Items.Count) { return null; }
        // The items change places; the space before each place stays where
        // it is, so a list written on one line or on many keeps its shape.
        var pieces = Pieces(node);
        var (a, b) = (Body(node, pieces, index), Body(node, pieces, other));
        pieces[index] = Lead(node, pieces, index).Concat(b).ToArray();
        pieces[other] = Lead(node, pieces, other).Concat(a).ToArray();
        var want = Pairs(shown).ToList();
        (want[index], want[other]) = (want[other], want[index]);
        return Checked(Join(node, pieces), list, want);
    }

    private static int LeadLength(XferSequenceNode list, List<byte[]> pieces, int i) {
        var item = (XferObjectNode)list.Items[i];
        return pieces[i].Length - (EndOf(item.Close!.Value) - item.Open.Offset);
    }
    private static byte[] Lead(XferSequenceNode list, List<byte[]> pieces, int i) => pieces[i][..LeadLength(list, pieces, i)];
    private static byte[] Body(XferSequenceNode list, List<byte[]> pieces, int i) => pieces[i][LeadLength(list, pieces, i)..];

    /// <summary>Takes an entry out of its list. An entry that holds a list
    /// of its own is not removed here: its pages would leave the menu with it.</summary>
    public string? Remove(string list, int index) {
        if (!Find(list, index, out var node, out var shown) || shown.Entries[index].HasList || _nodes.ContainsKey("in-" + index) && list == Top) { return null; }
        var pieces = Pieces(node);
        pieces.RemoveAt(index);
        var want = Pairs(shown).ToList();
        want.RemoveAt(index);
        var text = Join(node, pieces);
        // The lists inside later entries are known by their entry's index,
        // which a removal from the top list changes; the check reads the
        // top list alone, which is the one that changed.
        return Checked(text, list, want);
    }

    /// <summary>A title as the menu may show it: trimmed, on one line, not
    /// empty and not over <see cref="MaxTitle"/> characters; else null.</summary>
    public static string? CleanTitle(string? title) {
        var t = Regex.Replace(title ?? "", @"\s+", " ").Trim();
        return t.Length == 0 || t.Length > MaxTitle || t.Any(char.IsControl) ? null : t;
    }

    /// <summary>Gives an entry a new title.</summary>
    public string? Rename(string list, int index, string? title) {
        if (CleanTitle(title) is not { } clean || !Find(list, index, out var node, out var shown)) { return null; }
        var item = (XferObjectNode)node.Items[index];
        string text;
        if (PairOf(item, "title") is { } pair) {
            if (pair.Value is not XferScalarNode value) { return null; }
            text = Splice(value.Token.Offset, EndOf(value.Token), Quote(clean));
        }
        else {
            int at = item.Close!.Value.Offset;
            bool spaced = at > 0 && (_bytes[at - 1] == (byte)' ' || _bytes[at - 1] == (byte)'\n' || _bytes[at - 1] == (byte)'\t');
            text = Splice(at, at, (spaced ? "" : " ") + "title " + Quote(clean) + " ");
        }
        var want = Pairs(shown).ToList();
        want[index] = (want[index].Slug, clean);
        return Checked(text, list, want);
    }

    /// <summary>Adds an entry for a page: first in a feed's list, whose
    /// newest entry leads, and last in any other.</summary>
    public string? Add(string list, string? slug, string? title) {
        if (CleanTitle(title) is not { } clean || slug is null || !Regex.IsMatch(slug, "^[a-z0-9][a-z0-9_-]*$")) { return null; }
        var shown = _lists.FirstOrDefault(l => l.Key == list);
        if (shown is null || !_nodes.TryGetValue(list, out var node) || Slugs().Contains(slug)) { return null; }
        var pieces = Pieces(node);
        // The new entry is written as its neighbours are spaced: with the
        // space before the first entry when that is only space, else a line
        // of its own.
        string lead = " ";
        if (pieces.Count > 0) {
            var first = Encoding.UTF8.GetString(Lead(node, pieces, 0));
            lead = string.IsNullOrWhiteSpace(first) && first.Length > 0 ? first : "\n";
        }
        var entry = Encoding.UTF8.GetBytes(lead + "{ slug " + Quote(slug) + " title " + Quote(clean) + " }");
        var want = Pairs(shown).ToList();
        if (shown.Feed) { pieces.Insert(0, entry); want.Insert(0, (slug, clean)); }
        else { pieces.Add(entry); want.Add((slug, clean)); }
        var text = Join(node, pieces);
        // An empty list written as [] has no space before its bracket.
        if (shown.Entries.Count == 0) { text = Join(node, new[] { entry, Encoding.UTF8.GetBytes(" ") }); }
        return Checked(text, list, want);
    }
}
