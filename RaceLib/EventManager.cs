using Microsoft.Xna.Framework;
using Newtonsoft.Json;
using RaceLib.Format;
using RaceLib.Game;
using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Timing;
using Tools;

namespace RaceLib
{
    public class EventManager : IDisposable
    {
        public RaceManager RaceManager { get; protected set; }

        public Channel[] Channels { get { return Event.Channels; } }

        private Dictionary<Channel, Microsoft.Xna.Framework.Color> channelColour;

        private Event eventObj;
        public Event Event
        {
            get { return eventObj; }
            set
            {
                eventObj = value;
                OnEventChange?.Invoke();

                if (value != null)
                {
                    RaceManager.TimingSystemManager.SetEventMetaData(new EventMetaData(value.Name));
                }
            }
        }
        
        public Guid EventId { get; private set; }


        public event System.Action OnEventChange;
        public event System.Action OnPilotRefresh;

        public LapRecordManager LapRecordManager { get; set; }
        public ResultManager ResultManager { get; set; }
        public TimedActionManager TimedActionManager { get; set; }
        public RoundManager RoundManager { get; set; }
        public SpeedRecordManager SpeedRecordManager { get; set; }

        public event PilotChannelDelegate OnPilotChangedChannels;

        public event System.Action OnChannelsChanged;

        public ExportColumn[] ExportColumns { get; set; }

        public Profile Profile { get; private set; }

        public TrackFlightPath FlightPath { get; set; }

        public GameManager GameManager { get; set; }
        public RaceStringFormatter RaceStringFormatter { get; private set; }
        public ExternalRaceProvider[] ExternalRaceProviders { get; set; }

        public ProfilePictures ProfilePictures { get; private set; }
        public EventManager(Profile profile)
        {
            Profile = profile;
            Init();

            RaceStringFormatter = new RaceStringFormatter(this);

            ExportColumns = ExportColumn.Read(Profile);

            channelColour = new Dictionary<Channel, Microsoft.Xna.Framework.Color>();

            RaceManager.TimingSystemManager.Connect();
        }

        public virtual void Init()
        {
            RaceManager = new RaceManager(this);
            LapRecordManager = new LapRecordManager(RaceManager);
            ResultManager = new ResultManager(this);
            ResultManager.RaceResultsChanged += (race) => { QueueSaveFinalResults(); };
            TimedActionManager = new TimedActionManager();
            RoundManager = new RoundManager(this);
            SpeedRecordManager = new SpeedRecordManager(RaceManager);
            GameManager = new GameManager(this);
        }

        public void Dispose()
        {
            RaceManager.Dispose();
        }

        public Channel GetChannel(Pilot p)
        {
            PilotChannel pc = GetPilotChannel(p);
            if (pc != null)
            {
                return pc.Channel;
            }

            return Channels.FirstOrDefault();
        }

        public BandType GetBandType(Pilot p)
        {
            Channel channel = GetChannel(p);
            if (channel != null)
                return channel.Band.GetBandType();

            return BandType.Analogue;
        }

        public Pilot GetCreatePilot(string pilotName)
        {
            Pilot p = null;

            // Check the event..
            var pc = eventObj.PilotChannels.FirstOrDefault(pa => pa != null && pa.Pilot != null && !string.IsNullOrEmpty(pa.Pilot.Name) && pa.Pilot.Name.ToLower() == pilotName.ToLower());

            if (pc != null)
            {
                return pc.Pilot;
            }

            using (IDatabase db = DatabaseFactory.Open(EventId))
            {
                // check the db.
                if (pc == null)
                {
                    p = db.All<Pilot>().FirstOrDefault(pa => !string.IsNullOrEmpty(pa.Name) && pa.Name.ToLower() == pilotName.ToLower());
                }

                // Create
                if (p == null)
                {
                    p = Pilot.CreateFromName(pilotName);
                    db.Insert(p);
                }
            }
            return p;
        }

        public bool AddPilot(Pilot p)
        {
            Channel channel = LeastUsedChannel();

            return AddPilot(p, channel);
        }

        public Channel LeastUsedChannel()
        {
            Dictionary<Channel, int> counts = new Dictionary<Channel, int>();
            foreach (Channel[] shared in Channels.GetChannelGroups())
            {
                int count = Event.PilotChannels.Count(r => r.Channel.InterferesWith(shared));
                counts.Add(shared.FirstOrDefault(), count);
            }

            if (counts.Any())
            {
                return counts.OrderBy(kvp => kvp.Value).First().Key;
            }

            return Channels.FirstOrDefault();
        }

        public bool AddPilot(Pilot p, Channel c)
        {
            return AddPilot(new PilotChannel(p, c));
        }

        public bool AddPilot(PilotChannel pc)
        {
            if (eventObj.PilotChannels.Any(a => a.Pilot == pc.Pilot))
            {
                return false;
            }

            eventObj.PilotChannels.Add(pc);

            if (eventObj.RemovedPilots.Contains(pc.Pilot))
            {
                eventObj.RemovedPilots.Remove(pc.Pilot);
            }

            using (IDatabase db = DatabaseFactory.Open(EventId))
            {
                db.Upsert(pc);
                db.Upsert(pc.Pilot);
                db.Update(eventObj);
            }

            ProfilePictures.FindProfilePicture(pc.Pilot);

            OnPilotRefresh?.Invoke();

            return true;
        }

        public bool RemovePilot(Pilot pilot)
        {
            PilotChannel pilotChannel = GetPilotChannel(pilot); 
            if (pilotChannel != null)
            {
                Event.PilotChannels.Remove(pilotChannel);
                Event.RemovedPilots.Add(pilotChannel.Pilot);

                using (IDatabase db = DatabaseFactory.Open(EventId))
                {
                    db.Update(eventObj);
                }
                OnPilotRefresh?.Invoke();
                return true;
            }

            return false;
        }

        // Places a pilot by hand in Final Results, taking the place from anyone pinned there.
        public void PinFinalResult(Pilot pilot, int position)
        {
            List<FinalResultPin> pins = (Event.FinalResultPins ?? new FinalResultPin[0])
                .Where(p => p.Pilot != pilot.ID && p.Position != position).ToList();
            pins.Add(new FinalResultPin() { Pilot = pilot.ID, Position = position });
            SetFinalResultPins(pins);
        }

        public void UnpinFinalResult(Pilot pilot)
        {
            SetFinalResultPins((Event.FinalResultPins ?? new FinalResultPin[0]).Where(p => p.Pilot != pilot.ID));
        }

        public void ClearFinalResultPins()
        {
            SetFinalResultPins(new FinalResultPin[0]);
        }

        private void SetFinalResultPins(IEnumerable<FinalResultPin> pins)
        {
            using (IDatabase db = DatabaseFactory.Open(EventId))
            {
                Event.FinalResultPins = pins.OrderBy(p => p.Position).ToArray();
                db.Update(Event);
            }
            QueueSaveFinalResults();
        }

        // Saves the final results a moment after the last change, so a burst of changes
        // (eg every race's results being recalculated) only saves once.
        private void QueueSaveFinalResults()
        {
            TimedActionManager.Cancel(TimedActionManager.ActionTypes.SaveFinalResults);
            TimedActionManager.Enqueue(DateTime.Now.AddSeconds(2), TimedActionManager.ActionTypes.SaveFinalResults, SaveFinalResults);
        }

        public FinalResult[] GetFinalResults()
        {
            return new EventRanking(this).Calculate(ResultModes.Auto)
                .Select(p => new FinalResult() { ID = Guid.NewGuid(), Pilot = p.Pilot, Position = p.Position, Stage = p.Stage, Pinned = p.Pinned })
                .ToArray();
        }

        // Rewrites FinalResults.json from the current ranking.
        public void SaveFinalResults()
        {
            try
            {
                FinalResult[] results = GetFinalResults();

                using (IDatabase db = DatabaseFactory.Open(EventId))
                {
                    db.Delete(db.All<FinalResult>().ToArray());
                    db.Insert(results);
                }
            }
            catch (Exception e)
            {
                Logger.AllLog.LogException(this, e);
            }
        }

        public void SetEventLaps(int laps)
        {
            if (Event.RulesLocked)
                return;

            using (IDatabase db = DatabaseFactory.Open(EventId))
            {
                Event.Laps = laps;
                db.Update(Event);
            }

            RaceManager.SetTargetLaps(laps);

            OnEventChange?.Invoke();
        }

        public void SetEventType(EventTypes type, GameType gameType = null)
        {
            using (IDatabase db = DatabaseFactory.Open(EventId))
            {
                Event.EventType = type;

                if (gameType != null)
                {
                    Event.GameTypeName = gameType.Name;
                }
                else
                {
                    Event.GameTypeName = null;
                }

                db.Update(Event);

                Race current = RaceManager.CurrentRace;
                if (current != null)
                {
                    current.Round.EventType = type;
                    db.Update(current.Round);
                }
            }

            OnEventChange?.Invoke();
        }

        public void SetEventName(string name)
        {
            using (IDatabase db = DatabaseFactory.Open(EventId))
            {
                Event.Name = name;
                db.Update(Event);
            }

            OnEventChange?.Invoke();
        }

        public void SetPBLaps(int laps)
        {
            if (Event.RulesLocked)
                return;

            using (IDatabase db = DatabaseFactory.Open(EventId))
            {
                Event.PBLaps = laps;
                db.Update(Event);
            }

            OnEventChange?.Invoke();
        }

        public void SetRaceLength(int seconds)
        {
            using (IDatabase db = DatabaseFactory.Open(EventId))
            {
                Event.RaceLength = TimeSpan.FromSeconds(seconds);
                db.Update(Event);
            }

            OnEventChange?.Invoke();
        }

        public static bool CreateEvent(Profile profile, Event ev)
        {
            using (IDatabase db = DatabaseFactory.Open(Guid.Empty))
            {
                if (ev.Channels == null || ev.Channels.Length == 0)
                    ev.Channels = Channel.Read(profile);
                return db.Insert(ev);
            }
        }

        public virtual void LoadEvent(WorkSet workSet, WorkQueue workQueue, Guid eventId)
        {
            EventId = eventId;
            ProfilePictures = new ProfilePictures(EventId);

            workQueue.Enqueue(workSet, "Loading Event", () =>
            {
                using (IDatabase db = DatabaseFactory.Open(EventId))
                {
                    Event = db.LoadEvent();

                    Event.LastOpened = DateTime.Now;
                    db.Update(Event);

                    System.Diagnostics.Debug.Assert(Event != null);

                    UpdateRoundOrder(db);
                    CleanUpStages();
                }

                if (Event.Channels == null || !Event.Channels.Any())
                {
                    Event.Channels = Channel.LoadDisplayNames(Profile);
                }
                else
                {
                    Channel.LoadDisplayNames(Event);
                }

            });

            workQueue.Enqueue(workSet, "Checking Pilot Names", () =>
            {
                foreach (Pilot pilot in Event.Pilots)
                {
                    if (pilot != null)
                    {
                        pilot.Name = Tools.Ext.NoControlCharacters(pilot.Name);
                    }
                }
            });

            

            workQueue.Enqueue(workSet, "Loading Game Types", () =>
            {
                GameManager.LoadGameTypes(Profile);
                
                GameType gameType = GameManager.GetByName(Event.GameTypeName);
                GameManager.SetGameType(gameType);
            });

            workQueue.Enqueue(workSet, "Finding Profile Pictures", () =>
            {
                ProfilePictures.FindProfilePictures(Event.Pilots.ToArray());
            });

            workQueue.Enqueue(workSet, "Updating event object", () =>
            {
                using (IDatabase db = DatabaseFactory.Open(EventId))
                {
                    db.Update(Event);
                }
            });

            workQueue.Enqueue(workSet, "Loading Track", () =>
            {
                LoadTrack(Event.Track);
            });
        }

        public void LoadTrack(Track track)
        {
            Event.Track = track;
            FlightPath = new TrackFlightPath(Event.Track);
        }


        public void UpdateRoundOrder(IDatabase db)
        {
            lock (Event.Rounds)
            {
                if (Event.Rounds != null && Event.Rounds.Any(r => r.Order < 0))
                {
                    Round[] rounds = Event.Rounds.OrderBy(r => r.Order).ThenBy(r => r.Creation).ThenBy(r => r.RoundNumber).ToArray();

                    int order = 100;
                    foreach (Round r in rounds)
                    {
                        r.Order = order;
                        order += 100;
                    }

                    db.Update(rounds);
                }
            }
        }

        public void CleanUpStages()
        {
            using (IDatabase db = DatabaseFactory.Open(EventId))
            {
                Guid[] stageIds = RoundManager.Rounds.Where(r => r.Stage != null).Select(r => r.Stage.ID).ToArray();

                // Deleted (invalid) stages are kept so they can be restored
                Stage[] toDelete = db.All<Stage>().Where(s => s.Valid && !stageIds.Contains(s.ID)).ToArray();
                db.Delete(toDelete);
            }
        }

        public virtual void UnloadRaces(WorkSet workSet, WorkQueue workQueue)
        {
            workQueue.Enqueue(workSet, "Unloading Races", () =>
            {
                //Load any existing races
                RaceManager.Clear();
            });

            workQueue.Enqueue(workSet, "Unloading Results", () =>
            {
                ResultManager.Unload();
            });

            workQueue.Enqueue(workSet, "Unloading Records", () =>
            {
                LapRecordManager.Clear();
                SpeedRecordManager.Clear();
            });

            workQueue.Enqueue(workSet, "Loading Sheets", () =>
            {
                RoundManager.SheetFormatManager.Clear();
            });
        }

        public virtual void LoadRaces(WorkSet workSet, WorkQueue workQueue)
        {
            workQueue.Enqueue(workSet, "Loading Races", () =>
            {
                //Load any existing races
                RaceManager.LoadRaces(Event);
            });

            workQueue.Enqueue(workSet, "RoundRepair", RoundRepair);

            workQueue.Enqueue(workSet, "Loading Results", () =>
            {
                // Load points
                ResultManager.Load(Event);
            });

            workQueue.Enqueue(workSet, "Updating Records", () =>
            {
                LapRecordManager.UpdatePilots(Event.PilotChannels.Select(pc => pc.Pilot));
                SpeedRecordManager.Initialize();
            });

            workQueue.Enqueue(workSet, "Loading Sheets", () =>
            {
                RoundManager.SheetFormatManager.Load();

                // Brings FinalResults.json up to date, including for events from before it existed
                QueueSaveFinalResults();
            });
        }

        private void RoundRepair()
        {
            lock (Event.Rounds)
            {
                IEnumerable<Round> allRounds = Event.Rounds.Union(RaceManager.Races.Select(r => r.Round)).Distinct();

                if (allRounds.Count() > Event.Rounds.Count)
                {
                    Event.Rounds = allRounds.OrderBy(r => r.Order).ToList();
                }
            }
        }

        public void Update(GameTime gameTime)
        {
            if (RaceManager != null)
            {
                RaceManager.Update(gameTime);
            }

            if (TimedActionManager != null)
            {
                TimedActionManager.Update();
            }

            if (GameManager != null)
            {
                GameManager.Update(gameTime);
            }
        }

        public void SetChannelColors(IEnumerable<Microsoft.Xna.Framework.Color> colors)
        {
            channelColour.Clear();

            if (Channels == null || !Channels.Any())
                return;

            var ordered = Channels.OrderBy(c => c.Frequency).ThenBy(r => r.Band);
            var colorEnumer = colors.GetEnumerator();

            Channel last = null;
            foreach (Channel channel in ordered)
            {
                if (!channel.InterferesWith(last))
                {
                    if (!colorEnumer.MoveNext())
                    {
                        colorEnumer = colors.GetEnumerator();
                        colorEnumer.MoveNext();
                    }
                }

                Color color = colorEnumer.Current;
                if (!channelColour.ContainsKey(channel))
                {
                    channelColour.Add(channel, color);
                }
                last = channel;
            }

            Event.ChannelColors = colors.Select(c => "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2")).ToArray();

            using (IDatabase db = DatabaseFactory.Open(EventId))
            {
                db.Update(Event);
            }

            OnChannelsChanged?.Invoke();
        }
        
        public Color GetPilotColor(Pilot p)
        {
            Channel channel = GetChannel(p);
            return GetChannelColor(channel);
        }

        public Color GetCurrentRaceChannelColor(Channel c)
        {
            Race race = RaceManager.CurrentRace;
            return GetRaceChannelColor(race, c);
        }

        public Color GetRaceChannelColor(Race race, Channel c)
        {
            if (race != null && race.Round != null && race.Round.EventType == EventTypes.Game)
            {
                return GameManager.GetTeamColor(c);
            }
            return GetChannelColor(c);
        }

        public Color GetChannelColor(Channel c)
        {
            Color color;
            if (channelColour.TryGetValue(c, out color))
            {
                return color;
            }
            return Color.Red;
        }

        public void RemovePilots()
        {
            eventObj.RemovedPilots.AddRange(eventObj.PilotChannels.Where(p => !eventObj.RemovedPilots.Contains(p.Pilot)).Select(pc => pc.Pilot));
            eventObj.PilotChannels.Clear();

            using (IDatabase db = DatabaseFactory.Open(EventId))
            {
                db.Update(eventObj);
            }
        }

        public void RedistrubuteChannels()
        {
            var channelGroups = Channels.GetChannelGroups().ToArray();

            var pilotsByBandType = Event.PilotChannels
                .OrderBy(p => p.Pilot.Name)
                .GroupBy(p => p.Channel.Band.GetBandType());

            foreach (var bandGroup in pilotsByBandType)
            {
                var compatibleChannels = channelGroups
                    .Select(g => g.FirstOrDefault(c => c.Band.GetBandType() == bandGroup.Key))
                    .Where(c => c != null)
                    .ToArray();

                if (!compatibleChannels.Any())
                    continue;

                int counter = 0;
                foreach (var p in bandGroup)
                {
                    try
                    {
                        SetPilotChannel(p.Pilot, compatibleChannels[counter % compatibleChannels.Length]);
                    }
                    catch (Exception e)
                    {
                        Logger.Generation.LogException(this, e);
                    }
                    counter++;
                }
            }
        }

        public PilotChannel GetPilotChannel(Pilot p)
        {
            return Event.PilotChannels.FirstOrDefault(pc => pc.Pilot == p);
        }

        public void SetPilotChannels(Race race)
        {
            var cache = race.PilotChannelsSafe;
            foreach (var pc in cache)
            {
                SetPilotChannel(pc.Pilot, pc.Channel);
            }
        }

        public void SetPilotChannel(Pilot pi, Channel c)
        {
            if (pi == null)
                return;

            PilotChannel pc = GetPilotChannel(pi);
            if (pc == null)
                return;

            if (pc.Channel != c)
            {
                pc.Channel = c;

                using (IDatabase db = DatabaseFactory.Open(EventId))
                {
                    db.Update(pc);
                }

                if (RaceManager.HasPilot(pi) && !RaceManager.RaceRunning)
                {
                    RaceManager.ChangeChannel(c, pi);
                }

                OnPilotChangedChannels?.Invoke(pc);
            }
        }



        public bool CanExport(ExportColumn.ColumnTypes type)
        {
            return ExportColumns.Any(ec => ec.Enabled && ec.Type == type);
        }

        public IEnumerable<Tuple<Pilot, Channel>> GetPilotsFromLines(IEnumerable<string> pilots, bool assignChannel)
        {
            int channelIndex = 0;

            var channelLanes = Channels.GetChannelGroups().ToArray();

            foreach (string untrimmed in pilots)
            {
                string pilotname = untrimmed;

                string[] csv = pilotname.Split(',');
                if (csv.Length > 0)
                {
                    pilotname = csv[0];
                }

                pilotname = pilotname.Trim();

                Pilot p = Event.Pilots.FirstOrDefault(pa => pa != null && pa.Name.ToLower() == pilotname.ToLower());
                if (p != null)
                {
                    Channel c = GetChannel(p);
                    if (assignChannel)
                    {
                        if (channelIndex < channelLanes.Length)
                        {
                            var laneOptions = channelLanes[channelIndex];

                            var chosen = laneOptions.FirstOrDefault(r => r.Band.GetBandType() == c.Band.GetBandType());
                            if (chosen != null)
                            {
                                c = chosen;
                            }
                        }
                    }

                    yield return new Tuple<Pilot, Channel>(p, c);
                }
                channelIndex++;
                channelIndex = channelIndex % Channels.Length;
            }
        }

        public void AddPilotsFromLines(IEnumerable<string> pilots)
        {
            IEnumerable<Tuple<Pilot, Channel>> pcs = GetPilotsFromLines(pilots, true);
            foreach (Tuple<Pilot, Channel> pc in pcs)
            {
                Pilot p = pc.Item1;
                Channel c = pc.Item2;

                RaceManager.AddPilot(c, p);
            }
        }

        public string[][] GetResultsText(Units units, int decimalPlaces)
        {
            Race currentRace = RaceManager.CurrentRace;
            if (currentRace != null)
            {
                return ResultManager.GetResultsText(currentRace, units, decimalPlaces);
            }

            return new string[0][];
        }

        public SimpleEvent[] GetOtherEvents()
        {
            using (IDatabase db = DatabaseFactory.Open(Guid.Empty))
            {
                return db.GetSimpleEvents().Where(e => e.ID != Event.ID).ToArray();
            }
        }

        public Pilot[] GetOtherEventPilots(SimpleEvent e)
        {
            using (IDatabase db = DatabaseFactory.Open(e.ID))
            {
                Event loaded = db.LoadEvent();
                return loaded.Pilots.ToArray();
            }
        }

        public Pilot GetPilot(Guid iD)
        {
            return Event.Pilots.FirstOrDefault(p => p.ID == iD);
        }

        public Pilot GetPilot(string name)
        {
            return Event.Pilots.FirstOrDefault(p => p.Name == name);
        }

        public void RefreshPilots(IEnumerable<Pilot> editedPilots)
        {

            Event.RefreshPilots(editedPilots);
            foreach (Race r in RaceManager.Races)
            {
                r.RefreshPilots(editedPilots);
            }

            OnPilotRefresh?.Invoke();
        }

        public int GetMaxPilotsPerRace()
        {
            return Channels.GetChannelGroups().Count();
        }

        public int GetChannelGroupIndex(Channel channel)
        {
            int i = 0;
            foreach (var channelGroup in Channels.GetChannelGroups())
            {
                if (channelGroup.Contains(channel))
                {
                    return i;
                }
                i++;
            }
            return -1;
        }

        public IEnumerable<Channel> GetChannelGroup(int index)
        {
            int i = 0;
            foreach (var channelGroup in Channels.GetChannelGroups())
            {
                if (i == index)
                {
                    return channelGroup;
                }
                i++;
            }

            return new Channel[0];
        }

        public void AddFlag()
        {
            List<DateTime> flags = new List<DateTime>();
            if (Event.Flags != null)
            {
                flags.AddRange(Event.Flags);
            }

            flags.Add(DateTime.Now);

            Event.Flags = flags.ToArray();

            using (IDatabase db = DatabaseFactory.Open(EventId))
            {
                db.Update(Event);
            }
        }

        public void RefreshIfIsCurrent(params Race[] races)
        {
            if (races.Contains(RaceManager.CurrentRace))
            {
                OnPilotRefresh?.Invoke();
            }
        }

        public event System.Action<Race, Lap> OnJumpToReplay;
        public event System.Action<Race, Lap> OnJumpToReplaySecondWindow;

        public virtual bool HasReplay(Race race)
        {
            return false;
        }

        public void JumpToReplay(Race race, Lap lap = null)
        {
            OnJumpToReplay?.Invoke(race, lap);
        }

        public void JumpToReplaySecondWindow(Race race, Lap lap = null)
        {
            OnJumpToReplaySecondWindow?.Invoke(race, lap);
        }

        public virtual IEnumerable<EventTypes> GetEventTypes()
        {
            yield return EventTypes.Practice;
            yield return EventTypes.TimeTrial;
            yield return EventTypes.Race;
            yield return EventTypes.Endurance;
            yield return EventTypes.Freestyle;
            yield return EventTypes.CasualPractice;
            yield return EventTypes.Game;
        }
    }
}
