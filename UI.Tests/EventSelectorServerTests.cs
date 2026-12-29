using Newtonsoft.Json.Linq;
using RaceLib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Tools;
using UI.Nodes;
using Webb;
using Xunit;

namespace UI.Tests
{
    // The database factory and working directory are process-wide.
    [CollectionDefinition("Event selector server", DisableParallelization = true)]
    public class EventSelectorServerCollection { }

    // The web server on the event selection screen, with no event open.
    [Collection("Event selector server")]
    public class EventSelectorServerTests : IDisposable
    {
        private readonly DirectoryInfo data = Directory.CreateTempSubdirectory("ft-test-");
        private readonly DirectoryInfo previous = IOTools.WorkingDirectory;

        public EventSelectorServerTests()
        {
            IOTools.WorkingDirectory = data;
            Logger.Init(data.CreateSubdirectory("log"));
            data.CreateSubdirectory("httpfiles");
            DatabaseFactory.Init(new DB.DatabaseFactory(data, data.CreateSubdirectory("events")));
        }

        public void Dispose()
        {
            Logger.CleanUp();
            IOTools.WorkingDirectory = previous;
            data.Delete(true);
        }

        private static Event AddEvent(string name)
        {
            var ev = new Event { Name = name };
            using var db = DatabaseFactory.Open(Guid.Empty);
            Assert.True(db.Insert(ev));
            return ev;
        }

        private sealed class Opener : IEventSelector
        {
            public Profile Profile { get; init; }
            public readonly List<SimpleEvent> Created = new();
            public void EventCreated(SimpleEvent ev) => Created.Add(ev);
            public readonly TaskCompletionSource<Guid> Opened = new TaskCompletionSource<Guid>();
            public void OpenEvent(Guid eventId) { Opened.TrySetResult(eventId); }
        }

        private static int FreePort()
        {
            var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            int port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            return port;
        }

        private sealed class Selector : EventSelectorEditor
        {
            public Selector(SimpleEvent[] events) : base(events) { }
            public void Select(SimpleEvent e) { DoSetSelected(e); }
        }

        [Fact]
        public void OpenPicksTheRequestedEventNotTheSelectedOne()
        {
            var settings = ApplicationProfileSettings.Instance;
            var theme = Theme.Current;
            var instance = typeof(ApplicationProfileSettings).GetProperty(nameof(ApplicationProfileSettings.Instance));
            var current = typeof(Theme).GetProperty(nameof(Theme.Current));
            try
            {
                var colour = new ToolColor(50, 50, 50);
                instance.SetValue(null, new ApplicationProfileSettings());
                current.SetValue(null, new Theme { Shadows = false, Panel = colour, PanelAlt = colour, Hover = colour });

                var last = AddEvent("Last week");
                var next = AddEvent("Race Day");

                using var selector = new Selector(new[] { new SimpleEvent(last), new SimpleEvent(next) });
                selector.Select(selector.Objects.Single(e => e.ID == last.ID));
                Assert.Equal(last.ID, selector.Selected.ID);

                var opened = new List<Guid>();
                selector.OnOK += e => opened.Add(e.Selected.ID);
                selector.Open(Guid.NewGuid());
                Assert.Empty(opened);
                selector.Open(next.ID);
                Assert.Equal(new[] { next.ID }, opened);

                var created = AddEvent("Created via API");
                selector.AddCreatedEvent(new SimpleEvent(created));
                Assert.Equal(next.ID, selector.Selected.ID);
                selector.Open(created.ID);
                Assert.Equal(new[] { next.ID, created.ID }, opened);
            }
            finally
            {
                current.SetValue(null, theme);
                instance.SetValue(null, settings);
            }
        }

        private static async Task StartServer(EventWebServer server, Uri address)
        {
            server.Url = address.ToString();
            Assert.True(server.Start());
            for (int i = 0; i < 100 && !server.Listening; i++)
                await Task.Delay(50);
            Assert.True(server.Listening);
        }

        [Fact]
        public async Task CreateFromSelectorOpenAndSyncHeats()
        {
            var profile = new Profile(data, "Club");
            var channels = new[] { Channel.RaceBand[0], Channel.RaceBand[2] };
            Channel.Write(profile, channels);
            Timing.TimingSystemSettings.Write(profile, new Timing.TimingSystemSettings[] {
                new Timing.DummySettings { Role = Timing.TimingSystemRole.Primary, GenerateRandomLaps = false }
            });
            var opener = new Opener { Profile = profile };
            var address = new Uri("http://localhost:" + FreePort() + "/");
            using var http = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(10) };
            var id = Guid.NewGuid();
            const string events = "api/v1/app/events";
            using (var selector = new EventWebServer(null, null, opener))
            {
                await StartServer(selector, address);
                var request = $$"""{"id":"{{id}}","name":"Club Cup"}""";
                var create = await http.PostAsync(events, new StringContent(request));
                Assert.Equal(HttpStatusCode.Created, create.StatusCode);
                var item = JObject.Parse(await create.Content.ReadAsStringAsync());
                Assert.Equal(id, (Guid)item["id"]);
                Assert.False((bool)item["open"]);
                var retry = await http.PostAsync(events, new StringContent(request));
                Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
                Assert.Equal(id, Assert.Single(opener.Created).ID);
                Assert.Single(JArray.Parse(await http.GetStringAsync(events)));
                Assert.Null((string)JObject.Parse(await http.GetStringAsync("api/v1"))["eventId"]);
                Assert.False(opener.Opened.Task.IsCompleted);

                var open = await http.PostAsync(events + "/" + id + "/open", new StringContent("{}"));
                Assert.Equal(HttpStatusCode.OK, open.StatusCode);
                Assert.Equal(id, await opener.Opened.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            }

            using var manager = new EventManager(profile);
            ApiSandbox.DemoEvent.Load(manager, id);
            Assert.Equal(channels, manager.Channels);
            using var server = new EventWebServer(manager, null, null, Array.Empty<ToolColor>(), Path.Combine(data.FullName, "events"),
                appControl: new EventLayerAppControl(null));
            await StartServer(server, address);
            Assert.Equal(id, (Guid)JObject.Parse(await http.GetStringAsync("api/v1"))["eventId"]);

            async Task<int> Sync(string plan)
            {
                var result = await http.PostAsync("api/v1/meeting/sync", new StringContent(plan));
                var body = await result.Content.ReadAsStringAsync();
                Assert.True(result.IsSuccessStatusCode, body);
                return (int)JObject.Parse(body)["changed"];
            }

            Assert.Equal(3, await Sync("""
                {"pilots":[{"externalId":101,"name":"Jo","channel":"R1"}],
                 "rounds":[{"externalId":901,"name":"Qualifying","races":[
                    {"externalId":501,"pilots":[{"pilot":"ext:101","channel":"R1"}]}]}]}
                """));
            var heat = manager.RaceManager.Races.Single(r => r.ExternalID == 501);
            manager.RoundManager.RenameRound(heat.Round, "Morning");
            const string next = """
                {"addOnly":true,"rounds":[{"externalId":901,"name":"Qualifying","races":[
                  {"externalId":502,"pilots":[{"pilot":"ext:101","channel":"R3"}]}]}]}
                """;
            Assert.Equal(1, await Sync(next));
            Assert.Equal(0, await Sync(next));
            var second = manager.RaceManager.Races.Single(r => r.ExternalID == 502);
            Assert.Equal("Morning", second.Round.Name);
            Assert.Same(heat.Pilots.Single(), second.Pilots.Single());

            manager.RaceManager.SetRace(heat);
            manager.RaceManager.PreRaceStart();
            Assert.True(manager.RaceManager.PreRaceStartDelay);
            var switchEvent = await http.PostAsync(events + "/" + id + "/open", new StringContent("{}"));
            Assert.Equal(HttpStatusCode.Conflict, switchEvent.StatusCode);
            manager.RaceManager.CancelRaceStart(false);
        }

        [Fact]
        public async Task EventSelectorCanListAndOpenEvents()
        {
            var opener = new Opener();
            using var server = new EventWebServer(null, null, opener);
            server.Url = "http://localhost:" + FreePort() + "/";
            var ev = AddEvent("Race Day");
            Assert.True(server.Start());

            using var http = new HttpClient { BaseAddress = new Uri(server.Url), Timeout = TimeSpan.FromSeconds(10) };
            HttpResponseMessage info = null;
            for (int i = 0; info == null; i++)
            {
                try { info = await http.GetAsync("api/v1"); }
                catch (HttpRequestException) when (i < 50) { await Task.Delay(100); }
            }
            Assert.Null((string)JObject.Parse(await info.Content.ReadAsStringAsync())["eventId"]);

            foreach (string path in new[] { "event", "races", "stages", "race-control", "app", "settings" })
            {
                var refused = await http.GetAsync("api/v1/" + path);
                Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
                Assert.Contains("no_event", await refused.Content.ReadAsStringAsync());
            }
            Assert.Contains("No event is open", await http.GetStringAsync(""));
            Assert.Contains("null", await http.GetStringAsync("current"));
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("api/v1/openapi.json")).StatusCode);

            Assert.Contains("Race Day", await http.GetStringAsync("api/v1/app/events"));

            var open = await http.PostAsync("api/v1/app/events/" + ev.ID + "/open", new StringContent("{}"));
            Assert.Equal(HttpStatusCode.OK, open.StatusCode);
            Assert.Equal(ev.ID, await opener.Opened.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }

        [Fact]
        public async Task StoppingNeverWaitsForTheUIThread()
        {
            // A UI thread that never gets round to the call, because it's the one stopping the server.
            var queued = new TaskCompletionSource<Action>();
            var server = new EventWebServer(null, a => queued.TrySetResult(a), new Opener());
            server.Url = "http://localhost:" + FreePort() + "/";
            server.Start();

            using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
            _ = Task.Run(async () =>
            {
                while (!queued.Task.IsCompleted)
                {
                    try { await http.GetAsync("api/v1"); }
                    catch (HttpRequestException) { await Task.Delay(50); }
                }
            });
            await queued.Task.WaitAsync(TimeSpan.FromSeconds(10));

            await Task.Run(server.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
        }

        [Fact]
        public async Task ServerCanStopStraightAfterStarting()
        {
            int port = FreePort();
            for (int i = 0; i < 30; i++)
            {
                var server = new EventWebServer(null, null, new Opener());
                server.Url = "http://localhost:" + port + "/";
                server.Start();
                await Task.Delay(i % 5);
                await Task.Run(server.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
            }
        }

        [Fact]
        public void WorksWithoutItsStyleSheet()
        {
            // A file where the folder should be, so style.css can't be created.
            string folder = Path.Combine(data.FullName, "httpfiles");
            Directory.Delete(folder);
            File.WriteAllText(folder, "");

            using var server = new EventWebServer(null, null, new Opener());
            Assert.NotNull(server.RestApi);
        }

        [Fact]
        public async Task PortInUseRetriesUntilItIsFree()
        {
            // Both IPv4 and IPv6, or the server falls back to whichever is free.
            var socket = TcpListener.Create(0);
            socket.Start();
            try
            {
                var server = new EventWebServer(null, null, new Opener());
                server.Url = "http://localhost:" + ((IPEndPoint)socket.LocalEndpoint).Port + "/";
                server.Start();
                await Task.Delay(300);
                Assert.True(server.Running);
                Assert.False(server.Listening);

                socket.Stop();
                for (int i = 0; i < 100 && !server.Listening; i++)
                    await Task.Delay(100);
                Assert.True(server.Listening);

                await Task.Run(server.Dispose).WaitAsync(TimeSpan.FromSeconds(4));
                Assert.False(server.Listening);
            }
            finally { socket.Stop(); }
        }
    }
}
