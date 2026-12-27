using ApiSandbox;
using Microsoft.Xna.Framework;
using RaceLib;
using System;
using System.IO;
using System.Linq;
using Timing;
using Tools;
using UI.Nodes;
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
        }

        public void Dispose()
        {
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
    }
}
