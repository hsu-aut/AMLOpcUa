using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>Idea 28 (2026-11-29): Server › More › Station profile as PDF…</summary>
public class StationProfileWindowTests
{
    private static void Run(Func<OpcUaPlugin, InternalElementType, string, Task> body, bool plant = false, bool select = true)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-profile-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 1000, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(pki, "client"), WebViewDataFolder = Path.Combine(pki, "webview") };
                window.Content = plugin;
                try
                {
                    window.Show();
                    var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
                    var line = document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Line");
                    foreach (var (station, part, node) in new[] { ("Drilling", "Speed", "1167"), ("Sorting", "Gate", "1074") })
                    {
                        var e = line.InternalElement.Append(station).InternalElement.Append(part);
                        e.Attribute.Append("Value");
                        AnnexANodeId.Write(e, new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, node));
                    }
                    plugin.DocumentLoaded(document);
                    if (select) plugin.ChangeSelectedObject(line);
                    if (plant)
                    {
                        await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                        var url = plugin.PracticePlant!.EndpointUrl;
                        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                        await plugin.AttachClientAsync(client, url);
                    }
                    await body(plugin, line, pki);
                }
                finally
                {
                    await plugin.DisconnectAsync();
                    await plugin.StopPracticePlantAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void The_profile_of_a_line_is_a_pdf_with_a_page_per_station()
    {
        (bool PerChild, string Head, int Pages, string Message) seen = default;
        Run(async (plugin, _, pki) =>
        {
            var pdf = Path.Combine(pki, "profile.pdf");
            plugin.ShowStationProfile = async w =>
            {
                w.ChooseFile = () => pdf;
                var perChild = w.PagePerChild;
                await w.SaveAsync();
                var bytes = File.Exists(pdf) ? File.ReadAllBytes(pdf) : [];
                var text = System.Text.Encoding.Latin1.GetString(bytes);
                seen = (perChild, text.Length >= 5 ? text[..5] : "", Regex.Matches(text, @"/Type\s*/Page[^s]").Count, w.MessageText);
            };
            await plugin.ShowStationProfileWindowAsync();
        });

        Assert.True(seen.PerChild);
        Assert.Equal("%PDF-", seen.Head);
        Assert.Equal(2, seen.Pages);
        Assert.Contains("2 page(s)", seen.Message);
    }

    [Fact]
    public void With_a_server_connected_the_values_read_now_are_in_it()
    {
        (bool Offered, string Html) seen = default;
        Run(async (plugin, _, pki) =>
        {
            plugin.ShowStationProfile = async w =>
            {
                w.ChooseFile = () => Path.Combine(pki, "profile.pdf");
                w.Print = (html, _) => { seen.Html = html; return Task.CompletedTask; };
                seen.Offered = w.WithValues;
                await w.SaveAsync();
            };
            await plugin.ShowStationProfileWindowAsync();
        }, plant: true);

        Assert.True(seen.Offered);
        Assert.Contains("Values read", seen.Html);
        Assert.DoesNotContain("Values not read", seen.Html);
    }

    [Fact]
    public void Nothing_selected_it_takes_the_top_element_and_without_a_server_no_values()
    {
        (string Element, bool Values, bool ValuesEnabled) seen = default;
        Run(async (plugin, _, _) =>
        {
            plugin.ShowStationProfile = w =>
            {
                seen = (w.ElementText, w.WithValues, w.WithValuesEnabled);
                return Task.CompletedTask;
            };
            await plugin.ShowStationProfileWindowAsync();
        }, select: false);

        Assert.Equal(("Plant/Line", false, false), seen);
    }

    [Fact]
    public void Without_WebView2_the_profile_is_saved_as_a_web_page()
    {
        (bool Html, string Message) seen = default;
        Run(async (plugin, _, pki) =>
        {
            var pdf = Path.Combine(pki, "profile.pdf");
            plugin.ShowStationProfile = async w =>
            {
                w.ChooseFile = () => pdf;
                w.Print = (_, _) => throw new Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException("no runtime");
                await w.SaveAsync();
                seen = (File.Exists(Path.ChangeExtension(pdf, ".html")), w.MessageText);
            };
            await plugin.ShowStationProfileWindowAsync();
        });

        Assert.True(seen.Html);
        Assert.Contains("web page", seen.Message);
    }

    [Fact]
    public void A_second_click_while_saving_starts_nothing()
    {
        int printed = 0;
        Run(async (plugin, _, pki) =>
        {
            plugin.ShowStationProfile = async w =>
            {
                w.ChooseFile = () => Path.Combine(pki, "profile.pdf");
                w.Print = async (_, _) => { printed++; await Task.Delay(300); };
                await Task.WhenAll(w.SaveAsync(), w.SaveAsync());
            };
            await plugin.ShowStationProfileWindowAsync();
        });

        Assert.Equal(1, printed);
    }

    // Review 2026-11-29 (I4): whatever stops WebView2 from printing, the profile is saved as a web page.
    [Fact]
    public void Any_failure_of_printing_saves_a_web_page()
    {
        (bool Html, string Message) seen = default;
        Run(async (plugin, _, pki) =>
        {
            var pdf = Path.Combine(pki, "profile.pdf");
            plugin.ShowStationProfile = async w =>
            {
                w.ChooseFile = () => pdf;
                w.Print = (_, _) => throw new InvalidOperationException("PrintToPdf is not supported");
                await w.SaveAsync();
                seen = (File.Exists(Path.ChangeExtension(pdf, ".html")), w.MessageText);
            };
            await plugin.ShowStationProfileWindowAsync();
        });

        Assert.True(seen.Html);
        Assert.Contains("PrintToPdf is not supported", seen.Message);
    }

    // Review 2026-11-29 (I3): an element the query does not find by its ID is found by its path.
    [Fact]
    public void An_element_without_an_ID_still_gets_its_values()
    {
        string html = "";
        Run(async (plugin, line, pki) =>
        {
            line.ID = "";
            plugin.ShowStationProfile = async w =>
            {
                w.ChooseFile = () => Path.Combine(pki, "profile.pdf");
                w.Print = (h, _) => { html = h; return Task.CompletedTask; };
                await w.SaveAsync();
            };
            await plugin.ShowStationProfileWindowAsync();
        }, plant: true);

        Assert.Contains("Values read", html);
    }
}
