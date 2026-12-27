using ApiSandbox;
using RaceLib;
using System;
using System.IO;
using System.Linq;
using Timing;
using Tools;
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
    }
}
