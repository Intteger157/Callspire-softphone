#if WINDOWS
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Navigation;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MarkdownTable = Markdig.Extensions.Tables.Table;
using MarkdownTableCell = Markdig.Extensions.Tables.TableCell;
using MarkdownTableRow = Markdig.Extensions.Tables.TableRow;
using WpfList = System.Windows.Documents.List;
using WpfTable = System.Windows.Documents.Table;

namespace Softphone
{
    internal static class ReleaseNotesDocument
    {
        private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
            .DisableHtml()
            .UseAutoLinks()
            .UsePipeTables()
            .UseTaskLists()
            .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
            .UseEmojiAndSmiley()
            .Build();

        private static readonly FontFamily CodeFont = new("Consolas, Segoe UI Emoji");

        public static FlowDocument Create(string? markdown)
        {
            var document = new FlowDocument { PagePadding = new Thickness(0) };
            if (string.IsNullOrWhiteSpace(markdown))
                document.Blocks.Add(new Paragraph(new Run("No release notes available.")));
            else
                AddBlocks(Markdown.Parse(markdown, Pipeline), document.Blocks);
            return document;
        }

        public static FlowDocument CreatePlainText(string markdown) =>
            new(new Paragraph(new Run(markdown))) { PagePadding = new Thickness(0) };

        private static void AddBlocks(ContainerBlock markdown, BlockCollection blocks)
        {
            foreach (var block in markdown)
            {
                switch (block)
                {
                    case HeadingBlock heading:
                        var title = new Paragraph
                        {
                            FontSize = heading.Level switch { 1 => 20, 2 => 17, _ => 15 },
                            FontWeight = FontWeights.SemiBold,
                            Margin = new Thickness(0, 10, 0, 5),
                            KeepWithNext = true
                        };
                        AddInlines(heading.Inline, title.Inlines);
                        blocks.Add(title);
                        break;
                    case ParagraphBlock paragraph:
                        var text = new Paragraph { Margin = new Thickness(0, 0, 0, 8) };
                        AddInlines(paragraph.Inline, text.Inlines);
                        blocks.Add(text);
                        break;
                    case ListBlock list:
                        var items = new WpfList
                        {
                            MarkerStyle = list.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                            StartIndex = list.IsOrdered && int.TryParse(list.OrderedStart, out int start)
                                ? Math.Max(1, start) : 1,
                            Margin = new Thickness(0, 0, 0, 6),
                            Padding = new Thickness(20, 0, 0, 0)
                        };
                        foreach (var child in list)
                        {
                            if (child is ListItemBlock item)
                            {
                                var entry = new ListItem();
                                AddBlocks(item, entry.Blocks);
                                items.ListItems.Add(entry);
                            }
                        }
                        blocks.Add(items);
                        break;
                    case CodeBlock code:
                        var snippet = new Paragraph(new Run(code.Lines.ToString()))
                        {
                            FontFamily = CodeFont,
                            Padding = new Thickness(8),
                            Margin = new Thickness(0, 2, 0, 10)
                        };
                        snippet.SetResourceReference(TextElement.BackgroundProperty, "BackgroundDarkBrush");
                        blocks.Add(snippet);
                        break;
                    case QuoteBlock quote:
                        var quotation = new Section
                        {
                            BorderThickness = new Thickness(2, 0, 0, 0),
                            Padding = new Thickness(10, 0, 0, 0)
                        };
                        quotation.SetResourceReference(Section.BorderBrushProperty, "BorderBrush");
                        AddBlocks(quote, quotation.Blocks);
                        blocks.Add(quotation);
                        break;
                    case MarkdownTable table:
                        blocks.Add(CreateTable(table));
                        break;
                    case ThematicBreakBlock:
                        var divider = new Paragraph
                        {
                            FontSize = 1,
                            BorderThickness = new Thickness(0, 0, 0, 1),
                            Margin = new Thickness(0, 6, 0, 10)
                        };
                        divider.SetResourceReference(Paragraph.BorderBrushProperty, "BorderBrush");
                        blocks.Add(divider);
                        break;
                    case ContainerBlock container:
                        AddBlocks(container, blocks);
                        break;
                }
            }
        }

        private static WpfTable CreateTable(MarkdownTable markdown)
        {
            var table = new WpfTable { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 10) };
            foreach (var _ in markdown.ColumnDefinitions)
                table.Columns.Add(new TableColumn());

            var group = new TableRowGroup();
            table.RowGroups.Add(group);
            foreach (var row in markdown)
            {
                if (row is not MarkdownTableRow sourceRow)
                    continue;

                var targetRow = new TableRow();
                if (sourceRow.IsHeader)
                    targetRow.FontWeight = FontWeights.SemiBold;
                group.Rows.Add(targetRow);
                foreach (var sourceCell in sourceRow)
                {
                    if (sourceCell is not MarkdownTableCell cell)
                        continue;

                    var targetCell = new TableCell
                    {
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        Padding = new Thickness(5)
                    };
                    targetCell.SetResourceReference(TableCell.BorderBrushProperty, "BorderBrush");
                    AddBlocks(cell, targetCell.Blocks);
                    targetRow.Cells.Add(targetCell);
                }
            }
            return table;
        }

        private static void AddInlines(ContainerInline? markdown, InlineCollection inlines)
        {
            if (markdown == null) return;

            foreach (var inline in markdown)
            {
                switch (inline)
                {
                    case LiteralInline literal:
                        inlines.Add(new Run(literal.Content.ToString()));
                        break;
                    case HtmlEntityInline entity:
                        inlines.Add(new Run(entity.Transcoded.ToString()));
                        break;
                    case LineBreakInline line:
                        inlines.Add(line.IsHard ? new LineBreak() : new Run(" "));
                        break;
                    case CodeInline code:
                        var text = new Run(code.Content) { FontFamily = CodeFont };
                        text.SetResourceReference(TextElement.BackgroundProperty, "BackgroundDarkBrush");
                        inlines.Add(text);
                        break;
                    case EmphasisInline emphasis:
                        Span span = emphasis.DelimiterChar == '~'
                            ? new Span { TextDecorations = TextDecorations.Strikethrough }
                            : emphasis.DelimiterCount == 2 ? new Bold() : new Italic();
                        AddInlines(emphasis, span.Inlines);
                        inlines.Add(span);
                        break;
                    case LinkInline link:
                        Span linkText = CreateLink(link.GetDynamicUrl?.Invoke() ?? link.Url);
                        AddInlines(link, linkText.Inlines);
                        if (link.IsImage && linkText.Inlines.Count == 0)
                            linkText.Inlines.Add(new Run("Image"));
                        inlines.Add(linkText);
                        break;
                    case AutolinkInline autoLink:
                        Span url = CreateLink(autoLink.Url);
                        url.Inlines.Add(new Run(autoLink.Url));
                        inlines.Add(url);
                        break;
                    case TaskList task:
                        inlines.Add(new Run(task.Checked ? "☑ " : "☐ "));
                        break;
                    case ContainerInline container:
                        AddInlines(container, inlines);
                        break;
                }
            }
        }

        private static Span CreateLink(string? destination)
        {
            if (!Uri.TryCreate(destination, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                return new Span();

            var link = new Hyperlink { NavigateUri = uri };
            link.SetResourceReference(TextElement.ForegroundProperty, "AccentBlueBrush");
            link.RequestNavigate += OpenLink;
            return link;
        }

        private static void OpenLink(object sender, RequestNavigateEventArgs e)
        {
            e.Handled = true;
            try
            {
                Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
            }
            catch (Win32Exception ex)
            {
                MainWindow.Log($"[UpdateAvailableWindow] Could not open release notes link: {ex.Message}");
            }
        }
    }
}
#endif // WINDOWS
