using ApiSandbox;
using Microsoft.Xna.Framework;
using RaceLib;
using System;
using System.IO;
using System.Linq;
using Timing;
using Tools;
using UI.Nodes;
using Webb.Api;
using Xunit;

namespace UI.Tests
{
    // The database factory and working directory are process-wide.
    [CollectionDefinition("Sandbox", DisableParallelization = true)]
    public class SandboxCollection { }

    [Collection("Sandbox")]
    public class SandboxTests : IDisposable
    {
        private readonly DirectoryInfo data = Directory.CreateTempSubdirectory("ft-test-");
        private readonly DirectoryInfo previous = IOTools.WorkingDirectory;
        private readonly EventManager manager;
        private readonly RestApi api;

        public SandboxTests()
        {
            IOTools.WorkingDirectory = data;
            Logger.Init(data.CreateSubdirectory("log"));
            var events = data.CreateSubdirectory("events");
            data.CreateSubdirectory("httpfiles");
            DatabaseFactory.Init(new DB.DatabaseFactory(data, events));
            var profile = new Profile(data, "Sandbox");
            TimingSystemSettings.Write(profile, new TimingSystemSettings[] {
                new DummySettings { Role = TimingSystemRole.Primary, GenerateRandomLaps = false }
            });
            manager = new EventManager(profile);
            DemoEvent.Load(manager, DemoEvent.FindOrCreate(events));
            DemoEvent.FillIfEmpty(manager);
            api = new RestApi(manager, null, null);
        }

        public void Dispose()
        {
            api.Dispose();
            manager.Dispose();
            Logger.CleanUp();
            IOTools.WorkingDirectory = previous;
            data.Delete(true);
        }

        [Fact]
        public void AddingAMissedCrossingCountsThroughTheFinish()
        {
            var race = manager.RaceManager.Races.First(r => r.Ended);
            var pilot = race.Pilots.First();
            var finish = race.GetLastDetection(pilot);
            int laps = manager.ResultManager.GetResult(race, pilot).LapsFinished;

            manager.RaceManager.AddLapsToRace(race, pilot, new[] { finish.Time.AddSeconds(-10) });

            Assert.Same(finish, race.GetLastDetection(pilot));
            Assert.Equal(laps + 1, manager.ResultManager.GetResult(race, pilot).LapsFinished);
            using var db = DatabaseFactory.Open(manager.EventId);
            Assert.Equal(laps + 1, db.LoadResults().Single(r => r.Race == race && r.Pilot == pilot).LapsFinished);
        }

        private sealed class Editor : LapEditorNode
        {
            public Editor(RaceManager manager, Race race, Pilot pilot)
                : base(manager, race, pilot, race.GetLaps(l => l.Pilot == pilot), Color.Red) { }

            public void AddAndSave()
            {
                AddManualLaps(new[] { 3.0 });
                OnSplitLap(orderedLapContainers.First(l => l.Number == 1), 2);
                OkButton_OnClick(null);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void LateLapBelongsToTheEditedHeat(bool useEditor)
        {
            var races = manager.RaceManager;
            var selected = races.CurrentRace;
            var pilot = selected.Pilots.First();
            var race = races.GetRaces(pilot).Single(r => r.Ended);
            var laps = race.GetLaps(l => l.Pilot == pilot).ToArray();
            var time = laps.Max(l => l.End).AddSeconds(useEditor ? 3 : 0.1);

            if (useEditor)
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
                    new Editor(races, race, pilot).AddAndSave();
                }
                finally
                {
                    current.SetValue(null, theme);
                    instance.SetValue(null, settings);
                }
            }
            else
                races.AddManualLapWithRace(race, pilot, time, races.GetCurrentLapNumberWithRace(pilot, race) + 1);

            Assert.Same(selected, races.CurrentRace);
            Assert.Empty(selected.Detections);
            Assert.Equal(laps.Length + (useEditor ? 2 : 1), race.GetLaps(l => l.Pilot == pilot).Count());
            Assert.Contains(race.Detections, d => d.Pilot == pilot && d.Time == time);
        }

        private ApiRoute Post(string path)
        {
            return api.Router.Routes.Single(r => r.Method == "POST" && r.Template == path);
        }

        [Fact]
        public void CreateAndRetryLeaveTheCurrentEventOpen()
        {
            var create = Post("app/events");
            Assert.Equal(ApiRole.Admin, create.Role);
            var current = manager.Event;
            var id = Guid.NewGuid();
            var request = new ApiRequest { Status = create.SuccessStatus, Body = $$"""
                {"id":"{{id}}","name":"Club Cup","start":"2026-10-11","eventType":"TimeTrial",
                 "laps":5,"raceLengthSeconds":90,"channels":["5658","R3"]}
                """ };

            var item = (EventListItemDto)create.Handler(request);
            Assert.Equal(201, request.Status);
            Assert.Equal(id, item.Id);
            Assert.False(item.Open);
            request.Body = $$"""{"id":"{{id}}","name":"Retry"}""";
            Assert.Equal("Club Cup", ((EventListItemDto)create.Handler(request)).Name);
            Assert.Equal(200, request.Status);
            Assert.Same(current, manager.Event);

            using var opened = new EventManager(manager.Profile);
            DemoEvent.Load(opened, id);
            Assert.Equal("Club Cup", opened.Event.Name);
            Assert.Equal(new DateTime(2026, 10, 11), opened.Event.Start);
            Assert.Equal(EventTypes.TimeTrial, opened.Event.EventType);
            Assert.Equal(5, opened.Event.Laps);
            Assert.Equal(TimeSpan.FromSeconds(90), opened.Event.RaceLength);
            Assert.Equal(new[] { "R1", "R3" }, opened.Channels.Select(c => c.GetBandChannelText()));
            Assert.Empty(opened.Event.Pilots);
        }

        [Fact]
        public void NewEventUsesTheSelectorsDefaultsAndProfileChannels()
        {
            var channels = manager.Channels.Take(2).ToArray();
            Channel.Write(manager.Profile, channels);
            var expected = new Event();
            Assert.True(EventManager.CreateEvent(manager.Profile, expected));
            var item = (EventListItemDto)Post("app/events").Handler(new ApiRequest { Body = """{"name":"Race Day"}""" });
            using var db = DatabaseFactory.Open(item.Id);
            var ev = db.LoadEvent();
            Assert.NotEqual(expected.ID, ev.ID);
            Assert.Equal(expected.Start, ev.Start);
            Assert.Equal(expected.EventType, ev.EventType);
            Assert.Equal(expected.Laps, ev.Laps);
            Assert.Equal(expected.RaceLength, ev.RaceLength);
            Assert.Equal(channels, ev.Channels);
        }

        [Theory]
        [InlineData("{}", "name")]
        [InlineData("""{"id":"96dc3138-f54c-488d-93e1-6a2b7a1b2328","name":"Cup","channels":["R1","Q99"]}""", "Q99")]
        [InlineData("""{"name":"Cup","eventType":"bad"}""", "eventType")]
        [InlineData("""{"name":"Cup","eventType":"Race,TimeTrial"}""", "eventType")]
        [InlineData("""{"name":"Cup","laps":-1}""", "laps")]
        [InlineData("""{"name":"Cup","raceLengthSeconds":86401}""", "raceLengthSeconds")]
        public void BadRequestLeavesNoEvent(string body, string field)
        {
            var error = Assert.Throws<ApiException>(() => Post("app/events").Handler(new ApiRequest { Body = body }));
            Assert.Equal(400, error.Status);
            Assert.Contains(field, error.Message);
            Assert.Single(Directory.GetDirectories(IOTools.ResolveFromWorkingDirectory("events")));
        }

        private MeetingSyncResultDto Sync(string body)
        {
            return (MeetingSyncResultDto)Post("meeting/sync").Handler(new ApiRequest { Body = body });
        }

        [Fact]
        public void AddOnlyKeepsTheDirectorsChangesAndAddsTheNextHeat()
        {
            const string original = """
                {"pilots":[{"externalId":101,"name":"Jo","channel":"R1"}],
                 "rounds":[{"externalId":901,"name":"Qualifying","races":[
                    {"externalId":501,"pilots":[{"pilot":"ext:101","channel":"R1"}]}]}]}
                """;
            Assert.Equal(3, Sync(original).Changed);

            var races = manager.RaceManager;
            var heat = races.Races.Single(r => r.ExternalID == 501);
            var pilot = heat.Pilots.Single();
            var channel = manager.Channels.Single(c => c.GetBandChannelText() == "R3");
            races.SetRace(heat);
            Assert.True(races.ChangeChannel(channel, pilot));
            pilot.Name = "Jo G";
            manager.RoundManager.RenameRound(heat.Round, "Morning");

            var plan = new ApiRequest { Body = original }.BodyAs<MeetingPlanRequest>();
            plan.AddOnly = true;
            plan.Rounds.Single().Races.Add(new PlanRace
            {
                ExternalId = 502,
                Pilots = new() { new RacePilotRequest { Pilot = "Jo" } }
            });
            plan.DryRun = true;
            Assert.Equal(1, Sync(ApiJson.Serialize(plan)).Changed);
            Assert.DoesNotContain(races.Races, r => r.ExternalID == 502);

            plan.DryRun = false;
            Assert.Equal(1, Sync(ApiJson.Serialize(plan)).Changed);
            Assert.Equal(0, Sync(ApiJson.Serialize(plan)).Changed);
            Assert.Equal(channel, heat.GetChannel(pilot));
            Assert.Equal(channel, manager.GetChannel(pilot));
            Assert.Equal("Jo G", pilot.Name);
            Assert.Equal("Morning", heat.Round.Name);
            var next = races.Races.Single(r => r.ExternalID == 502);
            Assert.Same(heat.Round, next.Round);
            Assert.Same(pilot, next.Pilots.Single());

            Sync(original);
            Assert.Equal("R1", heat.GetChannel(pilot).GetBandChannelText());
            Assert.Equal("Qualifying", heat.Round.Name);
        }

        [Fact]
        public void AddOnlySeatsAnExistingPilotWithoutChangingTheirExternalId()
        {
            var pilot = manager.Event.Pilots.First();
            Sync($$"""
                {"addOnly":true,"pilots":[{"externalId":101,"name":"{{pilot.Name}}"}],
                 "rounds":[{"externalId":901,"races":[{"externalId":501,"pilots":[{"pilot":"ext:0101"}]}]}]}
                """);
            Assert.Equal(0, pilot.ExternalID);
            Assert.Same(pilot, manager.RaceManager.Races.Single(r => r.ExternalID == 501).Pilots.Single());

            var bad = Assert.Throws<ApiException>(() => Sync("""{"addOnly":true,"removeMissing":true}"""));
            Assert.Equal(400, bad.Status);
            Assert.Contains(manager.RaceManager.Races, r => r.ExternalID == 501);
        }
    }
}
