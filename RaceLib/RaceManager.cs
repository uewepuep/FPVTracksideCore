using Microsoft.Xna.Framework;
using RaceLib.Format;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Timers;
using Timing;
using Tools;

namespace RaceLib
{
    public class RaceManager : IDisposable
    {
        public TimingSystemManager TimingSystemManager { get; private set; }

        public Race CurrentRace { get; private set; }

        public event Action<Detection> OnSplitDetection;

        public event Lap.LapDelegate OnLapDetected;
        public event Action<IEnumerable<Lap>> OnLapSplit;
        public event Lap.LapDelegate OnLapDisqualified;
        public event Action<Race, Detection> OnDetectionDisqualified;

        public event Race.OnRaceEvent OnLapsRecalculated;
        public event Race.OnRaceEvent OnRaceCreated;
        public event Race.OnRaceEvent OnRaceStart;
        public event Race.OnRaceEvent OnRacePreStart;
        public event Action<Race, DateTime> OnRaceStartScheduled;
        public event Race.OnRaceEvent OnRaceChanged;
        public event Race.OnRaceEvent OnRaceResumed;
        public event Race.OnRaceEvent OnRacePilotsSet;

        public event Race.OnRaceEvent OnRaceReset;
        // Staggered start (TimeTrial + ApplicationProfileSettings.TimeTrialStaggeredStart):
        // fires once per pilot at the instant they get the go signal inside StartStaggered.
        // Args: race, pilot-channel, orderIndex (0-based), totalPilots, delay between pilots.
        public event Action<Race, PilotChannel, int, int, TimeSpan> OnPilotStartStaggered;
        public event Race.OnRaceEvent OnRaceEnd;
        public event Race.OnRaceEvent OnRaceClear;
        public event Action<Race, bool> OnRaceCancelled;
        public event Action<Race, TimeSpan> OnRaceTimeRemaining;
        public event Action<Race> OnRaceTimesUp;
        public event Action<Race, Pilot> OnPilotHandicapStart;

        public event Race.OnRaceEvent OnRaceRemoved;

        public event PilotChannelDelegate OnPilotAdded;
        public event PilotChannelDelegate OnPilotRemoved;

        public event Action<Channel, Pilot, bool> OnChannelCrashedOut;
        public event Action<Channel, Pilot> OnChannelRecovered;
        public event Action<Pilot, int> OnHitPackLimit;
        public bool CallOutPilotsBeforeRaceStart { get; set; }

        public bool CanRunRace
        {
            get
            {
                Race currentRace = CurrentRace;

                if (currentRace == null)
                    return false;

                if (currentRace.PilotCount == 0)
                    return false;

                if (currentRace.Running)
                    return false;

                if (currentRace.Ended)
                    return false;

                return true;
            }
        }

        public float PilotCount
        {
            get
            {
                Race currentRace = CurrentRace;

                if (currentRace == null)
                    return 0;

                return currentRace.PilotCount;
            }
        }

        public bool RaceFinished
        {
            get
            {
                Race currentRace = CurrentRace;

                if (currentRace == null)
                    return false;

                if (currentRace.Ended)
                    return true;

                return false;
            }
        }

        public bool RaceRunning
        {
            get
            {
                Race currentRace = CurrentRace;

                if (currentRace == null)
                    return false;

                if (currentRace.Running)
                    return true;

                return false;
            }
        }

        public bool RaceStarted { get { return RaceRunning || RaceFinished; } }

        public EventManager EventManager { get; private set; }
        public Lapalyser Lapalyser { get; private set; }

        public IEnumerable<Channel> FreeChannels
        {
            get
            {
                Race currentRace = CurrentRace;

                if (currentRace == null)
                    return EventManager.Channels;

                return currentRace.GetFreeFrequencies(EventManager.Channels);
            }
        }

        public TimeSpan ElapsedTime
        {
            get
            {
                Race currentRace = CurrentRace;

                TimeSpan time;

                if (RaceFinished)
                {
                    time = currentRace.End - currentRace.Start;
                }
                else
                {
                    if (RaceRunning)
                    {
                        time = DateTime.Now - currentRace.Start;
                    }
                    else
                    {
                        return TimeSpan.Zero;
                    }
                }

                time -= currentRace.TotalPausedTime;

                if (time < TimeSpan.Zero)
                    return TimeSpan.Zero;

                return time;
            }
        }

        public TimeSpan RemainingTime
        {
            get
            {
                if (EventManager.Event == null)
                {
                    return TimeSpan.Zero;
                }

                if (!RaceRunning && !RaceFinished)
                {
                    return EventManager.Event.RaceLength;
                }

                TimeSpan time = EventManager.Event.RaceLength - ElapsedTime;
                if (time < TimeSpan.Zero)
                    return TimeSpan.Zero;

                return time;
            }
        }

        public EventTypes EventType { get { return EventManager.Event.EventType; } set { EventManager.Event.EventType = value; } }
        public EventTypes RaceType
        {
            get
            {
                Race currentRace = CurrentRace;

                if (currentRace == null)
                {
                    return EventType;
                }

                return currentRace.Type;
            }
        }

        public int LeadLap
        {
            get
            {
                Race currentRace = CurrentRace;

                if (currentRace == null) return 0;
                return currentRace.LeadLap;
            }
        }

        public int TotalLaps
        {
            get
            {
                Race currentRace = CurrentRace;

                if (currentRace == null) return 0;
                return currentRace.TotalLaps;
            }
        }

        public Race[] Races
        {
            get
            {
                lock (races)
                {
                    return races.Where(r => r.Valid).ToArray();
                }
            }
        }

        private List<Race> races;

        public bool PreRaceStartDelay { get; protected set; }
        public bool StaggeredStart { get; private set; }

        public bool TimesUp
        {
            get
            {
                return RemainingTime <= TimeSpan.Zero && EventType != EventTypes.CasualPractice && EventManager.Event.RaceLength > TimeSpan.Zero;
            }
        }

        private TimeSpan lastTimeRemaining;
        private Random random;

        public int[] RemainingTimesToAnnounce { get; set; }

        public bool HasPilots
        {
            get
            {
                Race currentRace = CurrentRace;

                if (currentRace == null) return false;
                return currentRace.PilotCount > 0;
            }
        }

        private AutoResetEvent preRaceStartMutex;

        public RaceManager(EventManager eventManager)
        {
            preRaceStartMutex = new AutoResetEvent(false);
            random = new Random();
            EventManager = eventManager;
            RemainingTimesToAnnounce = new int[] { 0, 10, 30, 60 };
            Lapalyser = new Lapalyser(this);

            TimingSystemManager = new TimingSystemManager(eventManager.Profile);
            TimingSystemManager.DetectionEvent += OnDetection;
            TimingSystemManager.OnConnected += OnTimingSystemReconnect;
            TimingSystemManager.MarshallEvent += OnRaceMarshal;

            races = new List<Race>();
        }

        public void Dispose()
        {
            TimingSystemManager.Dispose();
        }

        // This race is not *complete* and is assumed to be filled out by sync..
        public Race GetCreateRace(Guid iD)
        {
            Race race = null;
            lock (races)
            {
                race = races.FirstOrDefault(r => r.ID == iD);
            }

            if (race == null)
            {
                race = new Race(EventManager.Event);
                race.ID = iD;
                lock (races)
                {
                    races.Add(race);
                }
            }

            return race;
        }

        public Race GetCreateRace(Round round, int number)
        {
            if (round == null)
                return null;

            Race race;
            lock (races)
            {
                race = races.FirstOrDefault(ra => ra.Round != null && ra.Round.EventType == round.EventType && ra.RoundNumber == round.RoundNumber && ra.RaceNumber == number && ra.Valid);
                if (race != null)
                {
                    return race;
                }
            }

            race = new Race(EventManager.Event);
            race.AutoAssignNumbers = false;
            race.RaceNumber = number;
            race.Round = round;

            AddRace(race);
            return race;
        }

        public int GetRaceCount(EventTypes type, Brackets bracket = Brackets.None)
        {
            lock (races)
            {
                return races.Count(r => r.Valid && r.Type == type && r.Bracket == bracket);
            }
        }

        public int GetRaceCount(Round round, Brackets bracket)
        {
            lock (races)
            {
                return races.Count(r => r.Valid && r.Round == round && r.Bracket == bracket);
            }
        }

        public int GetRaceCount(Round round)
        {
            lock (races)
            {
                return races.Count(r => r.Valid && r.Round == round);
            }
        }

        public IEnumerable<int> GetRaceNumbers(Round round)
        {
            lock (races)
            {
                return races.Where(r =>  r.Valid &&r.Round == round).Select(r => r.RaceNumber).OrderBy(i => i);
            }
        }

        public int GetMaxRoundNumber(EventTypes type)
        {
            Round[] ofType = EventManager.RoundManager.RoundsWhere(r => r.EventType == type).ToArray();

            lock (races)
            {
                if (!ofType.Any())
                {
                    return 0;
                }
                return ofType.Select(r => r.RoundNumber).Max();
            }
        }

        public bool AddPilot(Pilot p)
        {
            Channel c = EventManager.GetChannel(p);
            return AddPilot(c, p);
        }

        public bool AddPilot(Channel channel, Pilot p)
        {
            Logger.RaceLog.LogCall(this, channel, p);

            Race currentRace = CurrentRace;

            // if the current race has ended, make a new race
            if (currentRace != null && currentRace.Ended)
            {
                currentRace = null;
            }

            if (currentRace == null)
            {
                int maxRoundNumber = GetMaxRoundNumber(EventType);
                Round round = EventManager.RoundManager.GetCreateRound(maxRoundNumber, EventType);

                currentRace = new Race(EventManager.Event);
                currentRace.AutoAssignNumbers = true;
                currentRace.RaceNumber = GetRaceCount(round) + 1;

                currentRace.Round = round;
                CurrentRace = currentRace;

                AddRace(currentRace);

                OnRaceCreated?.Invoke(currentRace);
                OnRaceChanged?.Invoke(currentRace);
            }

            if (HasPilot(p))
            {
                return false;
            }

            if (!EventType.CanAddPilotsDuringRace())
            {
                if (currentRace.Running)
                {
                    Pilot other = currentRace.GetPilot(channel.Frequency);
                    if (other != p)
                    {
                        return false;
                    }
                }
            }

            if (!FreeChannels.Contains(channel))
                return false;

            if (EventManager.GetChannel(p) != channel)
            {
                EventManager.SetPilotChannel(p, channel);
            }

            PilotChannel pc;
            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                pc = currentRace.SetPilot(db, channel, p);
            }

            if (pc != null)
            {
                if (currentRace.AutoAssignNumbers)
                {
                    AutoAssignNumbers(currentRace);
                }
                
                OnPilotAdded?.Invoke(pc);
                return true;
            }

            return false;
        }

        private void AutoAssignNumbers(Race race)
        {
            int discoverRoundNumber = DiscoverRoundNumber(race);
            int newRoundNumber = Math.Max(discoverRoundNumber, race.RoundNumber);
            race.Round = EventManager.RoundManager.GetCreateRound(newRoundNumber, EventType);
            race.RaceNumber = GetRaceNumbers(race.Round).Max() + 1;

            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                db.Update(race);
            }
        }

        public bool ChangeChannel(Channel channel, Pilot pilot)
        {
            if (RemovePilotFromCurrentRace(pilot, false))
            {
                return AddPilot(channel, pilot);
            }
            return false;
        }

        public Channel GetFreeChannel(Race race, IEnumerable<Channel> channels = null)
        {
            if (channels == null)
            {
                channels = EventManager.Channels;
            }
            return race.GetFreeFrequencies(channels).FirstOrDefault();
        }

        public Channel GetFreeChannel(Channel prefered)
        {
            return FreeChannels.OrderByDescending(c => c.Frequency == prefered.Frequency).FirstOrDefault();
        }

        public Channel GetFreeChannel(Race race, BandType bandType, IEnumerable<Channel> channels = null)
        {
            if (channels == null)
            {
                channels = EventManager.Channels;
            }
            return race.GetFreeFrequencies(channels.Where(c => c.Band.GetBandType() == bandType)).FirstOrDefault();
        }

        public bool RemovePilotFromCurrentRace(Pilot p, bool canClearRace = true)
        {
            Logger.RaceLog.LogCall(this, p);

            Race currentRace = CurrentRace;

            if (currentRace == null)
                return false;

            if (RaceStarted)
            {
                return false;
            }

            PilotChannel pc;
            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                pc = currentRace.RemovePilot(db, p);
            }

            if (pc != null)
            {
                if (!RaceStarted && currentRace.PilotCount == 0 && canClearRace)
                {
                    RemoveRace(currentRace, true);
                    CurrentRace = null;
                }

                OnPilotRemoved?.Invoke(pc);

                return true;
            }
            return false;
        }

        public bool HasPilot(Pilot p)
        {
            Race currentRace = CurrentRace;

            if (currentRace == null)
                return false;

            return currentRace.HasPilot(p);
        }
        
        public int PackCount(Pilot p)
        {
            lock (races)
            {
                return races.Count(r => r.Valid && r.HasPilot(p) && r.Started);
            }
        }

        public PilotChannel ClearChannel(Channel channel)
        {
            Logger.RaceLog.LogCall(this, channel);

            Race currentRace = CurrentRace;

            if (currentRace == null)
                return null;

            if (currentRace.Running)
                return null;

            PilotChannel pc;
            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                pc = currentRace.ClearChannel(db, channel);
                db.Update(currentRace);
            }
            if (pc != null)
            {
                OnPilotRemoved?.Invoke(pc);
                return pc;
            }
            return null;
        }

        public int DiscoverRoundNumber(Race race)
        {
            if (race == null)
                return 0;

            int maxRound = 0;
            foreach (Pilot p in race.Pilots)
            {
                IEnumerable<Race> races = Races.Where(r => (r.Type == race.Type && r != race && r.Creation < race.Creation) && r.Pilots.Contains(p));
                if (races.Any())
                {
                    int round = races.Select(r => r.RoundNumber).Max();
                    maxRound = Math.Max(maxRound, round);
                }
            }

            return maxRound + 1;
        }

        public bool PreRaceStart()
        {
            PreRaceStartDelay = true;

            OnRacePreStart?.Invoke(CurrentRace);

            if (!SetListeningFrequencies(CurrentRace))
            {
                preRaceStartMutex.Set();
                return false;
            }

            preRaceStartMutex.Set();
            return true;
        }

        public virtual bool StartRace()
        {
            return StartRaceInLessThan(EventManager.Event.MinStartDelay, EventManager.Event.MaxStartDelay);
        }
                        
        public bool StartStaggered(TimeSpan delay, Action<PilotChannel> onStart)
        {
            if (!preRaceStartMutex.WaitOne(1000))
                return false;

            PreRaceStartDelay = false;
            StaggeredStart = true;
            DateTime now = DateTime.Now;

            Logger.RaceLog.LogCall(this, CurrentRace, delay);

            if (!StartDetection(ref now))
            {
                return false;
            }

            if (!CanRunRace)
            {
                StaggeredStart = false;
                return false;
            }

            Race currentRace = CurrentRace;

            if (currentRace == null)
            {
                StaggeredStart = false;
                return false;
            }

            if (!TimingSystemManager.IsDetecting)
            {
                StaggeredStart = false;
                return false;
            }

            PilotChannel[] pilotChannels = currentRace.PilotChannelsSafe.Where(pc => pc.Pilot != null)
                                          .OrderBy(pc => EventManager.LapRecordManager.GetTimePosition(pc.Pilot))
                                          .ThenBy(pc => pc.Channel.Frequency)
                                          .ToArray();

            currentRace.PrimaryTimingSystemLocation = EventManager.Event.PrimaryTimingSystemLocation;
            currentRace.TargetLaps = EventManager.Event.Laps;
            currentRace.Start = DateTime.Now;
            currentRace.End = default(DateTime);
            currentRace.AutoAssignNumbers = false;
            currentRace.TotalPausedTime = TimeSpan.Zero;

            lock (races)
            {
                if (!races.Contains(currentRace))
                {
                    races.Add(currentRace);
                    OnRaceCreated(currentRace);
                }
            }

            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                db.Upsert(currentRace);
                CheckEventStart(db);
            }

            OnRaceStart?.Invoke(currentRace);

            int totalPilots = pilotChannels.Length;
            int orderIndex = 0;
            foreach (PilotChannel pc in pilotChannels)
            {
                Thread.Sleep(delay);
                OnPilotStartStaggered?.Invoke(currentRace, pc, orderIndex, totalPilots, delay);
                onStart(pc);
                orderIndex++;
            }

            StaggeredStart = false;
            return true;
        }

        public bool StartRaceInLessThan(TimeSpan minDelay, TimeSpan maxDelay)
        {
            if (!preRaceStartMutex.WaitOne(1000))
                return false;

            if (minDelay < TimeSpan.FromSeconds(1))
                minDelay = TimeSpan.FromSeconds(1);

            TimeSpan delayLength = maxDelay - minDelay;
            TimeSpan randomTime = minDelay + TimeSpan.FromMilliseconds(delayLength.TotalMilliseconds * random.NextDouble());
            DateTime now = DateTime.Now;
            DateTime startTime = now + randomTime;

            Logger.RaceLog.LogCall(this, CurrentRace, minDelay, maxDelay, randomTime);
            if (!StartDetection(ref startTime))
            {
                return false;
            }

            if (!CanRunRace)
            {
                PreRaceStartDelay = false;
                return false;
            }

            Race currentRace = CurrentRace;

            if (currentRace == null)
            {
                PreRaceStartDelay = false;
                return false;
            }
            
            if (currentRace.Type.UsesTimingSystem())
            {
                if(!TimingSystemManager.IsDetecting)
                {
                    PreRaceStartDelay = false;
                    return false;
                }
            }

            OnRaceStartScheduled?.Invoke(currentRace, startTime);

            while (PreRaceStartDelay && DateTime.Now < startTime)
            {
                Thread.Sleep(1);
            }

            // If we've cancelled, race delay will be false.
            if (PreRaceStartDelay)
            {
                Logger.RaceLog.LogCall(this, CurrentRace, "Requested wait", randomTime, "Actual wait", DateTime.Now - now);
                CommitRaceStart(currentRace, startTime);
                PreRaceStartDelay = false;
            }
            return true;
        }

        protected void CommitRaceStart(Race currentRace, DateTime startTime)
        {
            currentRace.PrimaryTimingSystemLocation = EventManager.Event.PrimaryTimingSystemLocation;
            currentRace.TargetLaps = EventManager.Event.Laps;
            currentRace.Start = startTime;
            currentRace.End = default(DateTime);
            currentRace.TotalPausedTime = TimeSpan.Zero;
            currentRace.AutoAssignNumbers = false;

            lock (races)
            {
                if (!races.Contains(currentRace))
                {
                    races.Add(currentRace);
                    OnRaceCreated?.Invoke(currentRace);
                }
            }

            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                db.Upsert(currentRace);
                CheckEventStart(db);
            }

            OnRaceStart?.Invoke(currentRace);

            ScheduleHandicapStartCues(currentRace, startTime);
        }

        private void ScheduleHandicapStartCues(Race race, DateTime raceStart)
        {
            if (race == null || race.Round == null || !race.Round.Handicapped)
                return;

            foreach (RacePilotChannel pc in race.PilotChannelsSafe)
            {
                if (pc.Pilot == null)
                    continue;

                DateTime fireAt = raceStart + pc.HandicapOffset;
                TimeSpan delay = fireAt - DateTime.Now;
                if (delay < TimeSpan.Zero)
                    delay = TimeSpan.Zero;

                Pilot capturedPilot = pc.Pilot;
                Race capturedRace = race;
                Task.Delay(delay).ContinueWith(t =>
                {
                    if (CurrentRace != capturedRace || !capturedRace.Running)
                        return;
                    OnPilotHandicapStart?.Invoke(capturedRace, capturedPilot);
                }, TaskScheduler.Default);
            }
        }

        private void CheckEventStart(IDatabase db)
        {
            if (EventManager.Event.Start == default)
            {
                EventManager.Event.Start = DateTime.Now;
                db.Upsert(EventManager.Event);
            }
        }

        public bool CancelRaceStart(bool failure)
        {
            if (PreRaceStartDelay)
            {
                Logger.RaceLog.LogCall(this);

                PreRaceStartDelay = false;

                OnRaceCancelled?.Invoke(CurrentRace, failure);

                TimingSystemManager.EndDetection(EndDetectionType.Abort);

                return true;
            }
            return false;
        }

        protected bool SetListeningFrequencies(Race race)
        {
            if (race == null)
                return false;

            List<ListeningFrequency> frequencies = new List<ListeningFrequency>();
            bool enoughFrequenciesForEvent = TimingSystemManager.MaxPilots >= EventManager.Channels.Select(c => c.Frequency).Distinct().Count();
            if (enoughFrequenciesForEvent)
            {
                foreach (Channel eventChannel in EventManager.Channels)
                {
                    ListeningFrequency listeningFrequency;
                    PilotChannel pilotChannel = race.PilotChannelsSafe.FirstOrDefault(r => r.Channel.Frequency == eventChannel.Frequency);

                    Color color = EventManager.GetRaceChannelColor(race, eventChannel);

                    if (pilotChannel != null)
                    {
                        listeningFrequency = new ListeningFrequency(pilotChannel.PilotName, pilotChannel.Pilot.ID, eventChannel.Band.ToString(), eventChannel.Number, eventChannel.Frequency, pilotChannel.Pilot.TimingSensitivityPercent / 100.0f, color);
                        listeningFrequency.SimulatorPilotId = pilotChannel.Pilot.VelocidroneUID;
                    }
                    else
                    {
                        listeningFrequency = new ListeningFrequency(eventChannel.Band.ToString(), eventChannel.Number, eventChannel.Frequency, 0, color);
                    }

                    frequencies.Add(listeningFrequency);
                }

                Logger.RaceLog.LogCall(this, race, "Frequencies locked to receivers");
            }
            else
            {
                if (race.Type.ListenAllChannels())
                {
                    frequencies = EventManager.Channels.Select(c => new ListeningFrequency(c.Band.ToString(), c.Number, c.Frequency, 1, EventManager.GetChannelColor(c))).ToList();
                }
                else
                {
                    frequencies = race.PilotChannelsSafe.Select(pc =>
                    {
                        var lf = new ListeningFrequency(pc.PilotName, pc.Pilot.ID, pc.Channel.Band.ToString(), pc.Channel.Number, pc.Channel.Frequency, pc.Pilot.TimingSensitivityPercent / 100.0f, EventManager.GetRaceChannelColor(race, pc.Channel));
                        lf.SimulatorPilotId = pc.Pilot.VelocidroneUID;
                        return lf;
                    }).ToList();
                }

                Logger.RaceLog.LogCall(this, race, "Frequencies dynamically assigned to receivers");
            }

            if (!TimingSystemManager.SetListeningFrequencies(frequencies))
            {
                return false;
            }
            return true;
        }

        protected bool StartDetection(ref DateTime start)
        {
            Guid raceId = Guid.Empty;
            if (CurrentRace != null)
            {
                raceId = CurrentRace.ID;
            }

            var bracketString = CurrentRace.Bracket.ToString();
            if (CurrentRace.Bracket == Brackets.None)
            {
                bracketString = null;
            }

            if (!TimingSystemManager.StartDetection(ref start, new StartMetaData(raceId, CurrentRace.RaceNumber, CurrentRace.RoundNumber, CurrentRace.RaceName, bracketString))) 
            { 
                return false;
            }
            return true;
        }

        public virtual bool EndRace()
        {
            Logger.RaceLog.LogCall(this, CurrentRace);

            Race currentRace = CurrentRace;

            if (currentRace == null)
                return false;

            if (!currentRace.Running)
                return false;

            if (currentRace.Type.UsesTimingSystem())
            {
                TimingSystemManager.EndDetection(EndDetectionType.Normal);
            }

            currentRace.End = DateTime.Now;
            currentRace.TargetLaps = EventManager.Event.Laps;

            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                db.Update(currentRace);
            }

            EventManager.ResultManager.SaveResults(currentRace);

            OnRaceEnd?.Invoke(currentRace);

            return true;
        }

        public bool ClearRace()
        {
            Logger.RaceLog.LogCall(this, CurrentRace);

            Race currentRace = CurrentRace;

            if (currentRace == null)
                return false;

            Race current = currentRace;

            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                db.Update(currentRace);
                CurrentRace = null;
            }


            OnRaceChanged?.Invoke(null);
            OnRaceClear?.Invoke(current);

            return true;
        }

        public void ClearRace(Race race)
        {
            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                race.ClearPilots(db);
                db.Update(race);
            }
        }

        public void AddRace(Race race)
        {
            Logger.RaceLog.LogCall(this, CurrentRace);

            if (race == null)
                return;

            lock (races)
            {
                if (races.Contains(race))
                    return;

                races.Add(race);
            }

            race.Event = EventManager.Event;
            race.PrimaryTimingSystemLocation = EventManager.Event.PrimaryTimingSystemLocation;

            if (race.Type == EventTypes.CasualPractice)
            {
                SetupCasualPractice(race);
            }

            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                db.Upsert(race.PilotChannelsSafe);
                db.Upsert(race);
                db.Upsert(EventManager.Event);
            }

            OnRaceCreated?.Invoke(race);
        }

        public Race AddRaceToRound(Round round)
        {
            Race race = new Race(EventManager.Event);
            race.Round = round;
            race.RaceNumber = GetRaceCount(round) + 1;

            AddRace(race);
            UpdateRaceRoundNumbers();
            return race;
        }

        public void Clear()
        {
            lock (races)
            {
                races.Clear();
            }
        }

        public void LoadRaces(Event eve)
        {
            Race[] races;
            using (IDatabase db = DatabaseFactory.Open(eve.ID))
            {
                races = db.LoadRaces().ToArray();
            }

            foreach (Race race in races)
            {
                // Keep the event object synced in memory
                race.Event = eve;
            }

            LoadRaces(races);
        }

        public void LoadRaces(IEnumerable<Race> load)
        {
            Logger.RaceLog.LogCall(this);

            // no nulls.
            load = load.Where(r => r != null);

            lock (races)
            {
                // none already in
                load = load.Where(r => !races.Contains(r)).Distinct();
            }

            if (load.Any())
            {
                lock (races)
                {
                    races.AddRange(load);

                    foreach (Race race in races)
                    {
                        if (race.TargetLaps == 0)
                        {
                            race.TargetLaps = EventManager.Event.Laps;
                        }

                        foreach (Lap lap in race.Laps)
                        {
                            // When loading, we need to set the race object reference onto each Lap for performance quick access reasons.
                            lap.Race = race;

                            // Same with detections...
                            if (lap.Detection != null)
                            {
                                Detection d = race.Detections.FirstOrDefault(da => da.ID == lap.Detection.ID);
                                if (d != null)
                                {
                                    lap.Detection = d;
                                }
                            }
                        }
                    }
                }
            }
        }

        public void RemoveRace(Race remove, bool canRemoveEmptyRound)
        {
            Logger.RaceLog.LogCall(this, remove);

            if (CurrentRace == remove)
            {
                SetRace(null);
            }

            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                remove.Valid = false;
                db.Update(remove);
            }

            if (canRemoveEmptyRound && GetRaces(remove.Round).Count() == 0)
            {
                EventManager.RoundManager.RemoveRound(remove.Round);
            }

            UpdateRaceRoundNumbers();

            EventManager.ResultManager.ClearPoints(remove);
            OnRaceRemoved?.Invoke(remove);
        }

        public void NextRace(bool unfinishedOnly)
        {
            Race next = GetNextRace(unfinishedOnly);
            if (next != null)
            {
                SetRace(next);
            }
        }

        public void PrevRace()
        {
            Race next = GetPrevRace();
            if (next != null)
            {
                SetRace(next);
            }
        }

        public Race LastFinishedRace()
        {
            Race race = GetRaces(r => r.Ended && r.Valid).OrderByDescending(r => r.RaceOrder).FirstOrDefault();
            if (race != null)
            {
                return race;
            }
            return null;
        }

        public void SetTargetLaps(int laps)
        {
            Race current = CurrentRace;
            if (current != null)
            {
                current.TargetLaps = laps;
                using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
                {
                    db.Update(current);
                }
            }
        }

        public bool SetRace(Race race)
        {
            Logger.RaceLog.LogCall(this, race);

            Race currentRace = CurrentRace;

            if (currentRace != null && currentRace != race)
            {
                if (currentRace.Running)
                    return false;

                ClearRace();
            }
            CurrentRace = race;

            if (race != null && !race.Ended)
            {
                SetTargetLaps(EventManager.Event.Laps);
            }

            currentRace = CurrentRace;

            if (currentRace != null)
            {
                if (EventType != currentRace.Type)
                {
                    EventType = currentRace.Type;
                }

                if (EventType == EventTypes.CasualPractice)
                {
                    SetupCasualPractice(currentRace);
                }

                if (!currentRace.Ended)
                {
                    EventManager.SetPilotChannels(currentRace);
                }

                //Update the first detection so it matches the event so you can change it on an existing race and rerun it.
                currentRace.PrimaryTimingSystemLocation = EventManager.Event.PrimaryTimingSystemLocation;

                ComputeHandicapOffsets(currentRace);

                OnRaceChanged?.Invoke(currentRace);

                if (currentRace != null)
                {
                    foreach (var pc in currentRace.PilotChannelsSafe)
                    {
                        if (pc.Pilot != null && EventManager.Event.PackLimit > 0 && EventManager.Event.PackLimit < 1000 && currentRace.Ended == false)
                        {
                            int packCount = PackCount(pc.Pilot);
                            if (packCount >= EventManager.Event.PackLimit)
                            {
                                OnHitPackLimit?.Invoke(pc.Pilot, packCount);
                            }
                        }

                        OnPilotAdded?.Invoke(pc);
                    }
                }

                return true;
            }
            return false;
        }

        public void ComputeHandicapOffsets(Race race)
        {
            if (race == null || race.Round == null) return;
            if (!race.Round.Handicapped) return;
            if (race.Ended || race.Started) return;

            if (!race.Type.HasLaps())
            {
                Logger.RaceLog.LogCall(this, race, "Handicap requested but race type has no laps; skipping");
                return;
            }

            int targetLaps = race.TargetLaps > 0 ? race.TargetLaps : EventManager.Event.Laps;
            if (targetLaps <= 0)
            {
                Logger.RaceLog.LogCall(this, race, "Handicap requested but no lap target (TimesUp race); skipping");
                return;
            }

            int pbLaps = EventManager.Event.PBLaps;
            if (pbLaps <= 0) return;

            Dictionary<Pilot, TimeSpan> offsets = HandicapCalculator.Calculate(
                race.Pilots,
                targetLaps,
                pbLaps,
                EventManager.LapRecordManager);

            foreach (RacePilotChannel pc in race.PilotChannelsSafe)
            {
                if (pc.Pilot == null) continue;
                TimeSpan offset;
                pc.HandicapOffset = offsets.TryGetValue(pc.Pilot, out offset) ? offset : TimeSpan.Zero;
            }
        }

        public void SetupCasualPractice(Race race)
        {
            foreach (Channel channel in FreeChannels)
            {
                string bandChannel = channel.UIDisplayName;

                Pilot pilot = Pilot.CreateFromName(bandChannel + " (" + race.Round.RoundNumber + "-" + race.RaceNumber + ")");
                pilot.Phonetic = bandChannel;
                pilot.PracticePilot = true;


                using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
                {
                    db.Insert(pilot);
                    race.SetPilot(db, channel, pilot);
                }

                EventManager.AddPilot(pilot, channel);
            }
        }

        public void ResetRace()
        {
            ResetRace(CurrentRace);
        }

        public void ResetRace(Race race)
        {
            Logger.RaceLog.LogCall(this, race);

            if (race != null)
            {
                using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
                {
                    race.ResetRace(db);
                }
                EventManager.LapRecordManager.ResetRace(race);
                EventManager.ResultManager.ClearPoints(race);
                EventManager.GameManager.ClearRace(race);
                TimingSystemManager.RaceReset(race.ID);

                OnRaceReset?.Invoke(race);
            }
        }


        public int GetCurrentLapNumberWithRace(Pilot pilot, Race currentRace)
        {
            // Calculate which lap this is in..
            int lapCount = currentRace.GetValidLapsCount(pilot, true);

            // Account for the holeshot
            if (currentRace.PrimaryTimingSystemLocation == PrimaryTimingSystemLocation.Holeshot)
            {
                lapCount--;
            }

            return lapCount;
        }

        public int GetCurrentLapNumber(Pilot pilot)
        {
            Race currentRace = CurrentRace;

            if (currentRace == null)
                return 0;

            // Calculate which lap this is in..
            int lapCount = currentRace.GetValidLapsCount(pilot, true);

            // Account for the holeshot
            if (currentRace.PrimaryTimingSystemLocation == PrimaryTimingSystemLocation.Holeshot)
            {
                lapCount--;
            }

            return lapCount;
        }

        public bool HasFinishedAllLaps(Pilot pilot)
        {
            Race currentRace = CurrentRace;

            if (currentRace == null)
                return false;

            if (GetCurrentLapNumber(pilot) >= currentRace.TargetLaps)
            {
                return true;
            }

            return false;
        }

        public bool HasFinishedAllLaps()
        {
            Race currentRace = CurrentRace;

            if (currentRace == null)
                return false;

            foreach (Pilot p in currentRace.Pilots)
            {
                if (!HasFinishedAllLaps(p))
                {
                    return false;
                }
            }
            return true;
        }

        public void OnDetection(TimingSystemType type, int timingSystem, int freq, DateTime time, bool isLapEnd, int peak)
        {
            Race currentRace = CurrentRace;

            if (currentRace == null)
                return;

            if (!currentRace.Running)
                return;

            PilotChannel pilotChannel = currentRace.GetPilotChannel(freq);
            if (pilotChannel == null)
                return;

            Channel channel = pilotChannel.Channel;
            Pilot pilot = pilotChannel.Pilot;
            if (channel == null || pilot == null)
                return;

            if (RaceType == EventTypes.Game)
            {
                Detection d = new Detection(type, timingSystem, pilot, channel, time, 0, false, peak);

                using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
                {
                    db.Insert(d);
                }

                lock (currentRace.Detections)
                {
                    currentRace.Detections.Add(d);
                }

                EventManager.GameManager.OnDetection(d);
                return;
            }


            int lapCount = GetCurrentLapNumber(pilot);
            if (isLapEnd)
            {
                Detection d = new Detection(type, timingSystem, pilot, channel, time, lapCount + 1, isLapEnd, peak);
                AddLap(d);
            }
            else
            {
                Detection d = new Detection(type, timingSystem, pilot, channel, time, lapCount, isLapEnd, peak);
                if (currentRace.PrimaryTimingSystemLocation == PrimaryTimingSystemLocation.Holeshot)
                {
                    if (!currentRace.HasLap(d.Pilot))
                    {
                        d.Valid = false;
                    }
                }

                using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
                {
                    db.Insert(d);
                }

                lock (currentRace.Detections)
                {
                    currentRace.Detections.Add(d);
                }
                
                if (d.Valid)
                {
                    OnSplitDetection?.Invoke(d);
                }
            }
        }

        public void AddLap(Detection detection)
        {
            AddLap(CurrentRace, detection);
        }

        private void AddLap(Race currentRace, Detection detection)
        {
            Logger.RaceLog.LogCall(this, detection);

            if (currentRace == null)
                return;

            if (!currentRace.Type.HasLaps())
                return;

            Event eve = EventManager.Event;
            if (eve == null)
                return;

            // If its added manually by race director every lap is valid. All training laps are valid.
            // (Validate only auto detections in non-training events. A previous '||' here invalidated
            //  manual director-added laps in Race events - e.g. laps added during replay of a
            //  finished race, where TimesUp is true - contradicting the comment above.)
            if (detection.TimingSystemType != TimingSystemType.Manual && EventType != EventTypes.Training)
            {
                // We start the timer before the race start, so just ignore any times in there...
                // For handicapped pilots, gate against their personal staggered start instead of Race.Start.
                DateTime pilotStart = currentRace.GetHandicappedStart(detection.Pilot);
                if (pilotStart > detection.Time)
                {
                    detection.Valid = false;
                }

                //Inside race start ignore window. Which is disabled in the UI for holeshot..
                if (pilotStart + eve.RaceStartIgnoreDetections > detection.Time)
                {
                    detection.Valid = false;
                }

                // End of time + 1 lap
                if (TimesUp)
                {
                    // Get last lap
                    Lap last = currentRace.GetValidLapsLast(detection.Pilot, 1).FirstOrDefault();
                    if (last != null && last.EndRaceTime > EventManager.Event.RaceLength)
                    {
                        detection.Valid = false;
                    }
                }
            }

            Lap lap;
            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                lap = currentRace.RecordLap(db, detection);
            }

            // Only announce laps for the selected race.
            if (lap != null && currentRace == CurrentRace)
            {
                // Video timing (ArUco) decides short laps itself before they get here; its
                // later crossing is the real one, which Lapalyser's guess does not know.
                if (detection.TimingSystemType != TimingSystemType.Manual
                    && detection.TimingSystemType != TimingSystemType.Video)
                    Lapalyser.OnLap(lap);

                if (detection.Valid)
                {
                    OnLapDetected?.Invoke(lap);
                }
            }
        }

        public void AddManualSector(Pilot pilot, DateTime time, int timingSystemIndex)
        {
            Race currentRace = CurrentRace;
            if (currentRace == null)
                return;

            int lapNumber = GetCurrentLapNumber(pilot);

            Channel c = currentRace.GetChannel(pilot);

            Detection d = new Detection(TimingSystemType.Manual, timingSystemIndex, pilot, c, time, lapNumber, false, 0);

            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                db.Insert(d);
            }

            lock (currentRace.Detections)
            {
                currentRace.Detections.Add(d);
            }

            if (d.Valid)
            {
                OnSplitDetection?.Invoke(d);
            }
        }

        public void AddManualLapWithRace(Race race, Pilot pilot, DateTime time, int lapNumber)
        {
            Channel c = race.GetChannel(pilot);
            AddLap(race, new Detection(TimingSystemType.Manual, 0, pilot, c, time, lapNumber, true, 0));
            RecalcuateLaps(pilot, race);
            if (race != CurrentRace)
                RefreshPilotRecords(race, pilot);
        }

        // A lap the operator adds while watching the race (the Add Lap shortcuts, Alt + click, Add Lap Now).
        // While the race is running, a Primary timing system that implements ITimingSystemWithProvisionalLaps
        // may take it over; otherwise it's a standard manual lap.
        // The lap editor, marshalling and replay use AddManualLap, so their laps are never taken over.
        public void AddProvisionalLap(Pilot pilot, DateTime time)
        {
            Race currentRace = CurrentRace;
            if (currentRace != null && currentRace.Running)
            {
                Channel channel = currentRace.GetChannel(pilot);
                ITimingSystem[] primeSystems = TimingSystemManager.PrimeSystems;

                if (channel != null && primeSystems != null)
                {
                    foreach (ITimingSystemWithProvisionalLaps timingSystem in primeSystems.OfType<ITimingSystemWithProvisionalLaps>())
                    {
                        if (timingSystem.AddProvisionalLap(channel.Frequency, time))
                            return;
                    }
                }
            }

            AddManualLap(pilot, time);
        }

        public void AddManualLap(Pilot pilot, DateTime time)
        {
            Race currentRace = CurrentRace;
            if (currentRace == null)
                return;

            int newLapNumber = GetCurrentLapNumber(pilot) + 1;

            Channel c = currentRace.GetChannel(pilot);
            EventManager.RaceManager.AddLap(new Detection(TimingSystemType.Manual, 0, pilot, c, time, newLapNumber, true, 0));
            EventManager.RaceManager.RecalcuateLaps(pilot, currentRace);
        }

        public void AddManualLap(Pilot pilot, TimeSpan time)
        {
            Race currentRace = CurrentRace;
            if (currentRace == null)
                return;

            int newLapNumber = GetCurrentLapNumber(pilot) + 1;

            DateTime from = currentRace.Start;
            Lap last = currentRace.GetValidLaps(pilot, true).LastOrDefault();
            if (last != null)
            {
                from = last.Detection.Time;
            }

            DateTime dateTime;
            try
            {
                dateTime = from + time;
            }
            catch
            {
                dateTime = DateTime.MaxValue;
            }

            Channel c = currentRace.GetChannel(pilot);
            EventManager.RaceManager.AddLap(new Detection(TimingSystemType.Manual, 0, pilot, c, dateTime, newLapNumber, true, 0));
            EventManager.RaceManager.RecalcuateLaps(pilot, currentRace);
        }

        public IEnumerable<Race> FindRaces(IEnumerable<Tuple<Pilot, Channel>> pcs)
        {
            lock (races)
            {
                foreach (Race r in races)
                {
                    bool match = true;
                    foreach (var tup in pcs)
                    {
                        Channel c = r.GetChannel(tup.Item1);
                        if (c != tup.Item2)
                        {
                            match = false;
                            break;
                        }
                    }

                    if (match)
                    {
                        yield return r;
                    }
                }
            }
        }

        public void RecalcuateLaps(Pilot pilot, Race race)
        {
            Logger.RaceLog.LogCall(this, pilot, race);

            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                race.ReCalculateLaps(db, pilot);
            }

            OnLapsRecalculated?.Invoke(race);
        }


        public void Update(GameTime gameTime)
        {
            if (EventManager.Event.RaceLength != TimeSpan.Zero && RaceRunning && EventType != EventTypes.CasualPractice)
            {
                int[] timesToCheck = RemainingTimesToAnnounce;

                Race currentRace = CurrentRace;

                foreach (int timeSeconds in timesToCheck)
                {
                    TimeSpan timeSpan = TimeSpan.FromSeconds(timeSeconds);

                    if (lastTimeRemaining > timeSpan && RemainingTime <= timeSpan && currentRace != null)
                    {
                        if (timeSpan == TimeSpan.Zero)
                        {
                            OnRaceTimesUp?.Invoke(currentRace);
                        }
                        else
                        {
                            if (Math.Abs((timeSpan - RemainingTime).TotalSeconds) < 5)
                            {
                                OnRaceTimeRemaining?.Invoke(currentRace, timeSpan);
                            }
                        }
                    }
                }

                lastTimeRemaining = RemainingTime;
            }
        }

        public Race[] GetRaces(params Round[] rounds)
        {
            lock (races)
            {
                return races.Where(r => rounds.Contains(r.Round) && r.Valid).OrderBy(r => r.Round.Order).ThenBy(r => r.RaceOrder).ToArray();
            }
        }

        public Race[] GetRaces(Pilot p)
        {
            lock (races)
            {
                return races.Where(r => r.Valid && r.HasPilot(p)).ToArray();
            }
        }

        public Race[] GetRaces(Stage stage)
        {
            lock (races)
            {
                return races.Where(r => r.Valid && r.Round.Stage == stage).ToArray();
            }
        }

        public Race[] GetRaces(Func<Race, bool> predicate)
        {
            lock (races)
            {
                return races.Where(r => predicate(r)).ToArray();
            }
        }

        public Race[] GetRaceBetween(Round start, Round end) // Inclusive
        {
            return EventManager.RaceManager.GetRaces(r => r.Valid 
                                                  && r.Round != null 
                                                  && r.RoundNumber >= start.RoundNumber
                                                  && r.RoundNumber <= end.RoundNumber
                                                  && r.Round.EventType == end.EventType
                                                  && r.Round.Stage == end.Stage);
        }


        public IEnumerable<Race> GetRacesCopyIncludingInvalid()
        {
            // Copy races
            List<Race> copy;

            lock (races)
            {
                copy = races.ToList();
            }

            return copy;
        }


        public void DeleteRaces()
        {
            Logger.RaceLog.LogCall(this);
            lock (races)
            {
                using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
                {
                    foreach (Race race in races)
                    {
                        race.Valid = false;
                    }
                    db.Update(races);
                }
            }
        }
        
        public Race GetNextRace(bool unfinishedOnly, bool allowCurrent = true)
        {
            lock (races)
            {
                int currentOrder = 0;

                Race race = CurrentRace;
                if (race == null || unfinishedOnly)
                {
                    return races.Where(r => r.Valid && !r.Ended && r.PilotChannels.Any() && (r != race || allowCurrent)).OrderBy(r => r.Round.Order).ThenBy(r => r.RaceOrder).FirstOrDefault();
                }

                if (race != null)
                {
                    currentOrder = race.RaceOrder;
                }

                IEnumerable<Race> ordered = races.Where(r => r.Valid && r.RaceOrder > currentOrder && (r != race || allowCurrent)).OrderBy(r => r.Round.Order).ThenBy(r => r.RaceOrder);
                return ordered.FirstOrDefault();
            }
        }

        public Race GetNextRace(Race afterThisRace)
        {
            if (afterThisRace == null)
                return null;

            lock (races)
            {
                return races.Where(r => r.Valid && !r.Ended && r.PilotChannels.Any() && r.RaceOrder > afterThisRace.RaceOrder && r.Round.Order >= afterThisRace.Round.Order).OrderBy(r => r.Round.Order).ThenBy(r => r.RaceOrder).FirstOrDefault();
            }
        }

        public Race GetRaceByRaceId(Guid raceId)
        {
            lock (races)
            {
                IEnumerable<Race> raceRecords = races.Where(r => r.ID == raceId);
                return raceRecords.FirstOrDefault();
            }
        }

        public Race GetPrevRace()
        {
            lock (races)
            {
                int currentOrder = int.MaxValue;

                Race cr = CurrentRace;
                if (cr != null)
                {
                    currentOrder = cr.RaceOrder;
                    IEnumerable<Race> ordered = races.Where(r => r.Valid && r.RaceOrder < currentOrder).OrderByDescending(r => r.Round.Order).ThenByDescending(r => r.RaceOrder);
                    return ordered.FirstOrDefault();
                }
                return null;
            }
        }


        public void UpdateRaceRoundNumbers()
        {
            lock (races)
            {
                Logger.RaceLog.LogCall(this);
                using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
                {
                    var types = from round in EventManager.RoundManager.Rounds.Where(r => r.Valid).OrderBy(r => r.Order)
                                group round by round.EventType into newGroup
                                select newGroup;
                    
                    foreach (var roundTypeGroup in types)
                    {
                        int roundNumber = 1;
                        foreach (Round round in roundTypeGroup)
                        {
                            if (round.RoundNumber != roundNumber)
                            {
                                round.RoundNumber = roundNumber;
                                db.Update(round);
                            }

                            int raceNumber = 1;

                            IEnumerable<Race> races = GetRaces(round).OrderBy(r => r.RaceNumber).ThenBy(r => r.Creation);
                            foreach (Race race in races)
                            {
                                if (race.RaceNumber != raceNumber)
                                {
                                    race.RaceNumber = raceNumber;
                                    db.Update(race);
                                }
                                raceNumber++;

                            }
                            roundNumber++;
                        }
                    }
                }
            }
        }

        public string[][] GetRaceResultsText(Units units, int decimalPlaces)
        {
            List<string[]> output = new List<string[]>();
            foreach (Round round in EventManager.RoundManager.Rounds)
            {
                foreach (Race race in GetRaces(round).OrderBy(r => r.RaceNumber))
                {
                    output.Add(new string[] { "Race " + race.RoundRaceNumber });

                    List<string> line = new List<string>();
                    foreach (ExportColumn ec in EventManager.ExportColumns.Where(ec1 => ec1.Enabled))
                    {
                        line.Add(ec.ToString());
                    }

                    foreach (string[] resultLine in EventManager.ResultManager.GetResultsText(race, units, decimalPlaces))
                    {
                        output.Add(resultLine);
                    }
                }
            }
            return output.ToArray();
        }

        public string[][] GetRawLaps(int decimalPlaces)
        {
            return GetRawLaps(Races, decimalPlaces);
        }

        public string[][] GetRawLaps(Stage stage, int decimalPlaces)
        {
            if (stage == null)
            {
                return GetRawLaps(decimalPlaces);
            }

            return GetRawLaps(GetRaces(stage), decimalPlaces);
        }

        public string[][] GetRawLaps(IEnumerable<Race> exportRaces, int decimalPlaces)
        {
            List<string[]> output = new List<string[]>();

            output.Add(new string[] { "Stage", "Round", "Race", "Race Start", "Pilot", "Lap Number", "Length", "Race Time", "Valid" });
            foreach (Race race in exportRaces.OrderBy(r => r.Start))
            {
                foreach (Lap lap in race.Laps.OrderBy(l => l.End))
                {
                    if (lap.Detection == null || lap.Pilot == null)
                        continue;

                    Pilot pilot = EventManager.GetPilot(lap.Pilot.ID);

                    if (pilot != null)
                    {
                        List<string> line = new List<string>();

                        line.Add(race.Round?.Stage?.ToString() ?? "");
                        line.Add(race.RoundNumber.ToString());
                        line.Add(race.RaceNumber.ToString());
                        line.Add(race.Start.ToString());
                        line.Add(pilot.Name);
                        line.Add(lap.Number.ToString());
                        string exportFormat = "F" + decimalPlaces;
                        line.Add(lap.Length.TotalSeconds.ToString(exportFormat));
                        line.Add(lap.EndRaceTime.TotalSeconds.ToString(exportFormat));
                        line.Add(lap.Detection.Valid.ToString());
                        output.Add(line.ToArray());
                    }
                    
                }
            }

            return output.ToArray();
        }

        public Race GetRaceToRecover()
        {
            // find a race 
            Race toRecover;
            lock (races)
            {
                toRecover = races.Where(r => r.Running).OrderByDescending(r => r.Start).FirstOrDefault();
            }

            return toRecover;
        }

        public DateTime GetPauseStart(Race pausedRace)
        {
            DateTime startOfPause;
            if (pausedRace.Ended)
            {
                startOfPause = pausedRace.End;
            }
            else
            {
                if (pausedRace.Detections.Count > 0)
                {
                    startOfPause = pausedRace.Detections.OrderBy(d => d.Time).LastOrDefault().Time;
                }
                else
                {
                    startOfPause = pausedRace.Start;
                }
            }
            return startOfPause;
        }


        public bool ResumeRace(Race toResume)
        {
            Logger.RaceLog.LogCall(this, toResume);
            if (toResume == null)
            {
                return false;
            }

            DateTime startOfPause = GetPauseStart(toResume);

            if (startOfPause != default(DateTime))
            {
                TimeSpan pauseTime = DateTime.Now - startOfPause;
                toResume.TotalPausedTime = pauseTime;
            }

            if (toResume != CurrentRace)
            {
                SetRace(toResume);
            }

            if (!SetListeningFrequencies(toResume))
                return false;

            DateTime start = toResume.Start;

            if (!StartDetection(ref start))
                return false;

            if (toResume.Ended)
            {
                toResume.End = default(DateTime);
            }


            OnRaceResumed?.Invoke(toResume);

            return true;
        }

        public bool SwapPilots(Pilot newPilot, Channel newChannel, Race oldRace)
        {
            Race newRace = CurrentRace;
            if (CurrentRace == null)
                return false;

            PilotChannel oldPilotNewRace = newRace.GetPilotChannel(newChannel);
            PilotChannel newPilotOldRace = null;

            if (oldRace != null)
            {
                newPilotOldRace = oldRace.GetPilotChannel(newPilot);
            }

            bool success = false;

            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                success = newRace.SwapPilots(db, newPilot, newChannel, oldRace);
            }

            if (success)
            {
                if (oldPilotNewRace != null)
                    OnPilotRemoved?.Invoke(oldPilotNewRace);

                if (oldRace == CurrentRace)
                {
                    OnPilotRemoved?.Invoke(newPilotOldRace);
                
                    PilotChannel oldPilotOldRace = oldRace.GetPilotChannel(oldPilotNewRace.Pilot);
                    OnPilotAdded?.Invoke(oldPilotOldRace);
                }

                PilotChannel newPilotNewRace = newRace.GetPilotChannel(newPilot);
                OnPilotAdded?.Invoke(newPilotNewRace);
                return true;
            }

            return false;
        }

        private void OnTimingSystemReconnect(int count)
        {
            Logger.RaceLog.LogCall(this, "Timing system reconnect. Count: " + count);
            if (RaceRunning)
            {
                Logger.RaceLog.LogCall(this, CurrentRace, "Starting detection again..");
                if (SetListeningFrequencies(CurrentRace))
                {
                    DateTime now = DateTime.Now;
                    StartDetection(ref now);
                }
            }
        }

        public void GenerateResults(DummyTimingSystem dummyTimingSystem, Race race, bool finish)
        {
            if (race.Ended)
                return;

            CurrentRace = race;
            int requiredLaps = EventManager.Event.Laps;

            if (EventManager.Event.PrimaryTimingSystemLocation == PrimaryTimingSystemLocation.Holeshot)
                requiredLaps++;

            double avgLap = dummyTimingSystem.DummingSettings.TypicalLapTime.TotalSeconds;

            if (race.Type != EventTypes.Race && avgLap > 0)
            {
                requiredLaps = (int)Math.Ceiling(120 / avgLap);
            }

            race.Start = DateTime.Now.AddSeconds(-requiredLaps * 2 * avgLap);

            IEnumerable<Channel> shuffled = race.Channels;
            foreach (Channel channel in shuffled)
            {
                DateTime[] detections = dummyTimingSystem.GetTriggers(race.Start, requiredLaps).ToArray();

                foreach (DateTime detection in detections)
                {
                    OnDetection(TimingSystemType.Dummy, 0, channel.Frequency, detection, true, 1000);
                }
            }

            if (finish)
            {
                EndRace();
            }
            else
            {
                SetRace(race);
            }
        }

        public IEnumerable<Lap> SplitLap(Lap original, int splits)
        {
            Logger.RaceLog.LogCall(this, original);

            //New lap is before old lap.
            // New laps -- Original Lap 

            TimeSpan newLength = TimeSpan.FromSeconds(original.Length.TotalSeconds / splits);
            int timingSystem = 0; // Always the 0th(main) system

            DateTime lapStart = original.Start;
            DateTime lapEnd = lapStart;
            int lapNumber = original.Number;

            List<Lap> newLaps = new List<Lap>();
            for (int i = 0; i < (splits - 1); i++)
            {
                lapEnd = lapStart + newLength;

                Detection detection = new Detection(TimingSystemType.Manual, timingSystem, original.Pilot, original.Detection.Channel, lapEnd, lapNumber, true, 0);
                lock (original.Race.Detections)
                {
                    original.Race.Detections.Add(detection);
                }

                Lap newLap = new Lap(original.Race, original.Start, detection);
                lock (original.Race.Laps)
                {
                    original.Race.Laps.Add(newLap);
                }

                lapNumber++;
                lapStart = lapEnd;

                newLaps.Add(newLap);
            }

            original.Start = lapEnd;
            original.Detection.LapNumber = lapNumber;

            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                db.Insert(newLaps.Select(l => l.Detection));
                db.Insert(newLaps);

                db.Update(original.Race);
                db.Update(original);
                db.Update(original.Detection);

                original.Race.ReCalculateLaps(db, original.Pilot);
            }

            OnLapSplit?.Invoke(newLaps);

            OnLapsRecalculated?.Invoke(original.Race);

            return newLaps;
        }


        public void DisqualifySplit(Split split, Detection.ValidityTypes validityType = Detection.ValidityTypes.ManualOverride)
        {
            Lap lap = split.Race.GetLaps(l => l.Detection == split.Detection).FirstOrDefault();
            if (lap != null)
            {
                DisqualifyLap(lap, validityType);
            }
            else
            {
                SetDetectionValidity(split.Race, split.Detection, false, validityType);
            }
        }

        public void DisqualifyLap(Lap lap, Detection.ValidityTypes validityType = Detection.ValidityTypes.ManualOverride)
        {
            SetLapValidity(lap, false, validityType);
        }

        // Removes a lap and its detection entirely. Unlike disqualifying, this loses the lap, so
        // it is only for laps that can be rebuilt - e.g. ones a marshal recalculation replaced,
        // which the RSSI trace still holds. Disqualified first so records and UI drop it as usual.
        public void RemoveLap(Lap lap)
        {
            DisqualifyLap(lap, Detection.ValidityTypes.Marshall);

            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                lap.Race.RemoveLap(db, lap);
            }
        }

        public void SetLapValidity(Lap lap, bool valid, Detection.ValidityTypes validityType = Detection.ValidityTypes.ManualOverride)
        {
            SetDetectionValidity(lap.Race, lap.Detection, valid, validityType);
            OnLapDisqualified?.Invoke(lap);
        }

        public void SetDetectionValidity(Race race, Detection detection, bool valid, Detection.ValidityTypes validityType = Detection.ValidityTypes.ManualOverride)
        {
            // Don't change it if its the same.
            if (detection.Valid == valid)
                return;

            // Don't change it if it's already manually overrided and we're setting it to auto.
            if (detection.ValidityType == Detection.ValidityTypes.ManualOverride && validityType == Detection.ValidityTypes.Auto)
                return;

            detection.ValidityType = validityType;
            detection.Valid = valid;
            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                race.ReCalculateLaps(db, detection.Pilot);
                db.Update(race);
            }

            OnDetectionDisqualified?.Invoke(race, detection);
            OnLapsRecalculated?.Invoke(race);
        }

        // Applies a lap-timing correction for one pilot in one race, typically
        // worked out from split-gate crossings by an external lap-review tool:
        // lap-line crossings that were false are marked invalid (as Marshall) and
        // missed ones are added as manual lap-end detections at anchor time +
        // offset, the anchor being another crossing of the same pilot (so clock
        // differences between machines don't matter). Works on any race of the
        // open event, not just the current one. Everything is validated before
        // anything changes; adding is idempotent (a valid lap end already within
        // 250 ms of the target means it was applied before).
        public bool ApplyLapCorrection(Guid raceId, Guid pilotId, IEnumerable<Guid> invalidate, IEnumerable<KeyValuePair<Guid, long>> add, out string error)
        {
            error = null;
            Race race = GetRaceByRaceId(raceId);
            if (race == null)
            {
                error = "race not found in the open event";
                return false;
            }
            Pilot pilot = race.Pilots.FirstOrDefault(p => p != null && p.ID == pilotId);
            if (pilot == null)
            {
                error = "pilot is not in that race";
                return false;
            }

            Detection[] detections;
            lock (race.Detections)
            {
                detections = race.Detections.ToArray();
            }

            List<Detection> toInvalidate = new List<Detection>();
            foreach (Guid id in invalidate ?? Enumerable.Empty<Guid>())
            {
                Detection d = detections.FirstOrDefault(x => x.ID == id);
                if (d == null || d.Pilot != pilot)
                {
                    error = "detection " + id + " not found for that pilot";
                    return false;
                }
                if (!d.IsLapEnd)
                {
                    error = "detection " + id + " is not a lap-line crossing";
                    return false;
                }
                toInvalidate.Add(d);
            }

            List<DateTime> toAdd = new List<DateTime>();
            foreach (KeyValuePair<Guid, long> a in add ?? Enumerable.Empty<KeyValuePair<Guid, long>>())
            {
                Detection anchor = detections.FirstOrDefault(x => x.ID == a.Key);
                if (anchor == null || anchor.Pilot != pilot)
                {
                    error = "anchor detection " + a.Key + " not found for that pilot";
                    return false;
                }
                if (a.Value <= 0 || a.Value > 600000)
                {
                    error = "offset out of range";
                    return false;
                }
                toAdd.Add(anchor.Time.AddMilliseconds(a.Value));
            }

            foreach (Detection d in toInvalidate)
            {
                SetDetectionValidity(race, d, false, Detection.ValidityTypes.Marshall);
            }

            if (toAdd.Any())
            {
                AddLapsToRace(race, pilot, toAdd);
            }
            else if (toInvalidate.Any())
            {
                RefreshPilotRecords(race, pilot);
            }

            Logger.RaceLog.LogCall(this, race, pilot, "lap correction", toInvalidate.Count, toAdd.Count);
            return true;
        }

        // Adds manual lap-line crossings to ANY race of the open event — unlike
        // AddLap/AddManualLap, which only act on the current race — then rebuilds
        // the pilot's laps, results and lap records. Idempotent: a valid lap end
        // already within 250 ms of a requested time is left alone. Returns the
        // detections actually created.
        public List<Detection> AddLapsToRace(Race race, Pilot pilot, IEnumerable<DateTime> times)
        {
            List<Detection> created = new List<Detection>();
            Channel channel = race.GetChannel(pilot);
            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                foreach (DateTime time in times)
                {
                    bool already = race.GetValidDetections(pilot).Any(x => x.IsLapEnd && Math.Abs((x.Time - time).TotalMilliseconds) < 250);
                    if (already)
                        continue;

                    Detection d = new Detection(TimingSystemType.Manual, 0, pilot, channel, time, 0, true, 0);
                    race.RecordLap(db, d);
                    created.Add(d);
                }
                race.ReCalculateLaps(db, pilot);
                db.Update(race);
            }
            OnLapsRecalculated?.Invoke(race);
            RefreshPilotRecords(race, pilot);
            return created;
        }

        // After laps change outside the live timing path (an edit to a finished
        // race), the pilot's lap and speed records must be rebuilt or the "best
        // lap" shown in the UI and exports keeps the old value. Results are
        // already rebuilt by ResultManager's OnLapsRecalculated handler.
        public void RefreshPilotRecords(Race race, Pilot pilot)
        {
            if (pilot == null)
                return;

            EventManager.LapRecordManager.ClearPilot(pilot);
            EventManager.LapRecordManager.UpdatePilot(pilot);
            EventManager.SpeedRecordManager.UpdatePilot(pilot);
        }

        public Race GetPreviousRace(Pilot pilot, Race race)
        {
            return GetRaces(pilot).Where(r => r.RaceOrder < race.RaceOrder).OrderByDescending(r => r.RaceOrder).FirstOrDefault();
        }

        public IEnumerable<Channel> GetChannels(IEnumerable<Race> races)
        {
            return races.SelectMany(r => r.Channels).Distinct();
        }

        public struct PreferedChannel
        {
            public Channel Channel { get; set; }
            public int ChangeCount { get; set; }

            public override string ToString()
            {
                return Channel.ToString() + " change " + ChangeCount;
            }
        }

        private PreferedChannel GetPreferedChannel(Pilot pilot, int raceOrder)
        {
            PreferedChannel preferedChannel = new PreferedChannel();

            Race[] pilotRaces = GetRaces(r => r.HasPilot(pilot) && r.Valid && r.RaceOrder < raceOrder).ToArray();
            preferedChannel.ChangeCount = pilot.CountChannelChanges(pilotRaces);

            preferedChannel.Channel = pilotRaces.Where(r => r.RaceOrder < raceOrder).OrderByDescending(r => r.RaceOrder).Select(r => r.GetChannel(pilot)).FirstOrDefault();
            if (preferedChannel.Channel == null)
            {
                preferedChannel.Channel = EventManager.GetChannel(pilot);
            }

            return preferedChannel;
        }

        public IEnumerable<(Pilot Pilot, Channel Channel)> OrderPilotsForChannelAssignment(IEnumerable<Pilot> pilots, int raceOrder = int.MaxValue)
        {
            Pilot[] pilotArray = pilots.ToArray();

            Dictionary<Pilot, PreferedChannel> pilotPrefered = pilotArray.ToDictionary(p => p, p => GetPreferedChannel(p, raceOrder));

            // Count how many pilots want each channel
            Dictionary<Channel, int> contention = pilotPrefered.Values
                .Where(pc => pc.Channel != null && pc.Channel != Channel.None)
                .GroupBy(pc => pc.Channel)
                .ToDictionary(g => g.Key, g => g.Count());

            // Uncontested pilots go first, then contested ordered by most channel changes
            return pilotArray
                .OrderBy(p => contention.TryGetValue(pilotPrefered[p].Channel, out int c) && c > 1 ? 1 : 0)
                .ThenByDescending(p => pilotPrefered[p].ChangeCount)
                .Select(p => (p, pilotPrefered[p].Channel));
        }

        public void OptimiseChannels(IDatabase db, Race race)
        {
            if (race.Ended)
            {
                return;
            }

            IEnumerable<(Pilot Pilot, Channel Channel)> orderedPilots = OrderPilotsForChannelAssignment(race.Pilots, race.RaceOrder);

            if (!race.ClearPilots(db))
            {
                return;
            }

            foreach ((Pilot pilot, Channel channel) in orderedPilots)
            {
                Channel preferedChannel = channel;

                if (!race.IsFrequencyFree(preferedChannel))
                {
                    preferedChannel = GetFreeChannel(race, preferedChannel.Band.GetBandType());
                }

                if (preferedChannel == null)
                {
                    preferedChannel = GetFreeChannel(race);
                }

                race.SetPilot(db, preferedChannel, pilot);
            }
        }


        public Pilot GetPilot(Channel channel)
        {
            Race race = CurrentRace;
            if (race != null)
            {
                return race.GetPilot(channel);
            }
            return null;
        }

        public Pilot GetPilot(IEnumerable<Channel> channels)
        {
            Race race = CurrentRace;
            if (race != null)
            {
                return race.GetPilot(channels);
            }
            return null;
        }

        public void CrashedOut(Pilot pilot, Channel channel, bool manual)
        {
            if (EventManager.RaceManager.RaceRunning && pilot != null && channel != null)
            {
                OnChannelCrashedOut?.Invoke(channel, pilot, manual);
            }
        }

        public void Recovered(Pilot pilot, Channel channel)
        {
            if (EventManager.RaceManager.RaceRunning && pilot != null && channel != null)
            {
                OnChannelRecovered?.Invoke(channel, pilot);
            }
        }

        public bool SetPilot(Race race, Channel channel, Pilot toAdd, bool revalidateLaps = true)
        {
            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                if (race.SetPilot(db, channel, toAdd, true) != null)
                {
                    if (race.Ended)
                    {
                        Lap[] laps = race.GetLaps(l => l.Detection.Channel == channel);
                        foreach (Lap lap in laps)
                        {
                            if (revalidateLaps)
                            {
                                lap.Detection.Valid = true;
                            }
                            lap.Detection.Pilot = toAdd;
                        }
                        db.Update(race);

                        EventManager.LapRecordManager.ClearPilot(toAdd);
                        EventManager.LapRecordManager.UpdatePilot(toAdd);
                        EventManager.SpeedRecordManager.UpdatePilot(toAdd);
                        EventManager.ResultManager.SaveResults(race);
                    }
                    OnRacePilotsSet?.Invoke(race);
                    return true;
                }
                return false;
            }
        }

        // Replaces a pilot in a race on the same channel. If the race has ended, their laps go to the new pilot.
        public bool ChangePilot(Race race, Pilot oldPilot, Pilot newPilot)
        {
            Logger.RaceLog.LogCall(this, race, oldPilot, newPilot);

            Channel channel = race.GetChannel(oldPilot);
            if (channel == null || race.Pilots.Contains(newPilot))
                return false;

            // Remove without invalidating the laps, so any lap validity changes (marshalling etc) are kept
            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                if (race.RemovePilot(db, oldPilot, true) == null)
                    return false;
            }

            if (!SetPilot(race, channel, newPilot, false))
                return false;

            if (race.Ended)
            {
                EventManager.LapRecordManager.ClearPilot(oldPilot);
                EventManager.LapRecordManager.UpdatePilot(oldPilot);
                EventManager.SpeedRecordManager.UpdatePilot(oldPilot);
            }
            return true;
        }

        public PilotChannel RemovePilot(Race race, Pilot pilot, bool force = false)
        {
            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                PilotChannel result = race.RemovePilot(db, pilot, force);
                if (race.Ended)
                {
                    Lap[] laps = race.GetLaps(l => l.Detection.Pilot == pilot);
                    foreach (Lap lap in laps)
                    {
                        lap.Detection.Valid = false;
                    }
                    db.Update(race);

                    EventManager.LapRecordManager.ClearPilot(pilot);
                    EventManager.LapRecordManager.UpdatePilot(pilot);
                    EventManager.SpeedRecordManager.UpdatePilot(pilot);
                    EventManager.ResultManager.SaveResults(race);
                }
                OnRacePilotsSet?.Invoke(race);
                return result;
            }
        }

        private void OnRaceMarshal(ITimingSystem timingSystem, MarshalData marshalData)
        {
            try
            {
                Logger.RaceLog.Log(this, "Processing race marshal data for pilot: " + marshalData.PilotName);

                // Find the race
                Race race = null;
                if (CurrentRace?.ID == marshalData.RaceID)
                {
                    race = CurrentRace;
                }
                else
                {
                    race = GetRaceByRaceId(marshalData.RaceID);
                    if (race == null)
                    {
                        Logger.RaceLog.Log(this, "Could not find race with ID: " + marshalData.RaceID);
                        return;
                    }
                }

                // Find the pilot
                PilotChannel pilotChannel = race.PilotChannels.FirstOrDefault(pc => pc.Pilot != null && pc.Pilot.ID == marshalData.PilotID);

                if (pilotChannel == null)
                {
                    pilotChannel = race.PilotChannels.FirstOrDefault(pc => pc.Pilot != null && pc.Pilot.Name == marshalData.PilotName);
                    if (pilotChannel == null)
                    {
                        Logger.RaceLog.Log(this, "Could not find pilot for race marshal data");
                        return;
                    }
                    Logger.RaceLog.Log(this, "Mismatch on Pilot ID but override with name, sent ID: " + marshalData.PilotID + " matched name ID: " + pilotChannel.Pilot.ID);
                }

                // Both sides send every lap, deleted ones included, so the two lists pair up by
                // index once both are in time order. Our own corrections echo back unchanged.
                Lap[] laps = race.GetLaps(l => l.Pilot == pilotChannel.Pilot).OrderBy(l => l.End).ToArray();
                MarshalLap[] marshalLaps = marshalData.Laps.OrderBy(ml => ml.RaceTime).ToArray();

                DateTime start = race.Start;

                int lapNumber = 0;
                for (; lapNumber < laps.Length; lapNumber++)
                {
                    Lap lap = laps[lapNumber];

                    MarshalLap marshalLap = lapNumber < marshalLaps.Length ? marshalLaps[lapNumber] : null;
                    if (marshalLap == null || !marshalLap.Valid)
                    {
                        DisqualifyLap(lap, Detection.ValidityTypes.Marshall);
                        continue;
                    }

                    // RH round trips times as float milliseconds, so ignore sub-ms differences.
                    if ((lap.EndRaceTime - marshalLap.RaceTime).Duration() >= TimeSpan.FromMilliseconds(1))
                    {
                        lap.End = start + marshalLap.RaceTime;
                        lap.Detection.Time = lap.End;
                        lap.UpdateLength();

                        using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
                        {
                            db.Update(race);
                            db.Update(lap);
                            db.Update(lap.Detection);
                        }
                    }

                    SetLapValidity(lap, true, Detection.ValidityTypes.Marshall);
                }

                for (; lapNumber < marshalLaps.Length; lapNumber++)
                {
                    MarshalLap marshalLap = marshalLaps[lapNumber];
                    if (marshalLap.Valid)
                    {
                        AddManualLapWithRace(race, pilotChannel.Pilot, start + marshalLap.RaceTime, lapNumber);
                    }
                }

                EventManager.LapRecordManager.UpdatePilot(pilotChannel.Pilot);
                EventManager.RaceManager.RecalcuateLaps(pilotChannel.Pilot, race);
            }
            catch (Exception ex)
            {
                Logger.RaceLog.LogException(this, ex);
            }
        }

        public void SetRacePilots(Race race, IEnumerable<Tuple<Pilot, Channel>> toSet, bool optimiseChannels)
        {
            using (IDatabase db = DatabaseFactory.Open(EventManager.EventId))
            {
                race.ClearPilots(db);

                foreach (var pc in toSet)
                {
                    race.SetPilot(db, pc.Item2, pc.Item1);
                }

                if (optimiseChannels)
                {
                    OptimiseChannels(db, race);
                }
            }

            OnRacePilotsSet?.Invoke(race);
        }
        public IEnumerable<Pilot> GetPilotsOnChannelLastRace(IEnumerable<Channel> channels)
        {
            Race[] finished = GetRaces(r => r.Valid && r.Ended).OrderByDescending(r => r.Start).ToArray();

            List<Pilot> returned = new List<Pilot>();

            foreach (Race race in finished)
            {
                Pilot p = race.GetPilot(channels);
                if (p != null && !returned.Contains(p))
                {
                    returned.Add(p);
                    yield return p;
                }
            }
        }
    }
}
