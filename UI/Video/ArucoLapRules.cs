using RaceLib;
using System;
using System.Collections.Generic;
using System.Linq;
using Timing;
using Timing.Aruco;
using Tools;

namespace UI.Video
{
    /// <summary>
    /// Lap rules for ArUco timing, applied before a crossing reaches RaceManager, plus the
    /// provisional manual lap that gives way to ArUco.
    ///
    /// Lapalyser's automatic check is written for RF timers: of two detections closer than the
    /// Min Lap Time it cannot tell which is false, so it guesses from the neighbouring lap
    /// lengths. ArUco knows: a gate pass ends when the marker leaves view, so a marker that
    /// drops out on the way through reports an early crossing and then the real one. So while
    /// Validation Time is on, ArUco laps skip that check (they are TimingSystemType.Video, which
    /// RaceManager leaves out) and are decided here instead: two crossings closer than the
    /// Primary's Validation Time, then the event's Min Lap Time, before the lap is recorded.
    ///
    /// The rules themselves are in <see cref="ArucoLapDecisions"/>, which knows nothing of
    /// RaceLib and is tested on its own (Timing.Tests). This class maps the race to it and
    /// applies what it decides.
    ///
    /// While an ArUco race is running, the live manual laps - the Add Lap shortcuts (Alt + 1-8
    /// by default), Alt + click on a channel and Add Lap Now - reach here through
    /// RaceManager.AddProvisionalLap: the lap they record is provisional and gives way to ArUco
    /// instead of always being kept. The replay, marshal screen and lap editor never offer
    /// their laps, so those stay the standard manual lap.
    ///
    /// Only acts while an ArUco system is the Primary, its Validation Time is above 0 and a race
    /// is running. A dropped crossing is still in the marker-count log, so the marshal screen
    /// can bring it back. Owned by <see cref="ArucoTimingManager"/>.
    /// </summary>
    public class ArucoLapRules : IDisposable
    {
        private readonly EventManager eventManager;
        private readonly RaceManager raceManager;
        private readonly TimingSystemManager timingSystemManager;

        // Crossings arrive on the detection threads and manual laps on the UI thread. Each decides
        // from the laps the others may be changing, so all of them run under this lock.
        private readonly object sync = new object();

        // Laps entered with Add Lap during an ArUco race. Both kinds of manual lap are
        // TimingSystemType.Manual, so this is the only way to tell the ones that give way to ArUco
        // from the ones that never do.
        // By reference: BaseObject hashes on ID, which the database only assigns when the lap is
        // recorded, after the detection has gone into the set.
        private readonly HashSet<Detection> provisionalDetections = new HashSet<Detection>(ReferenceEqualityComparer.Instance);

        public ArucoLapRules(EventManager eventManager, TimingSystemManager timingSystemManager)
        {
            this.eventManager = eventManager;
            this.timingSystemManager = timingSystemManager;
            raceManager = eventManager.RaceManager;

            // The timing systems are rebuilt on every settings change, so hook each new set.
            timingSystemManager.OnInitialise += Attach;
            raceManager.OnRaceStart += ClearProvisionalLaps;
            raceManager.OnRaceReset += ClearProvisionalLaps;
            Attach();
        }

        public void Dispose()
        {
            timingSystemManager.OnInitialise -= Attach;
            raceManager.OnRaceStart -= ClearProvisionalLaps;
            raceManager.OnRaceReset -= ClearProvisionalLaps;

            foreach (ArucoTimingSystem sys in ArucoSystems)
            {
                if (sys.CrossingHandler == OnCrossing)
                {
                    sys.CrossingHandler = null;
                }
                if (sys.ProvisionalLapHandler == OnProvisionalLap)
                {
                    sys.ProvisionalLapHandler = null;
                }
            }
        }

        private IEnumerable<ArucoTimingSystem> ArucoSystems
        {
            get
            {
                return timingSystemManager.TimingSystems?.OfType<ArucoTimingSystem>() ?? Enumerable.Empty<ArucoTimingSystem>();
            }
        }

        private ArucoTimingSystem Primary
        {
            get
            {
                return timingSystemManager.PrimeSystems?.OfType<ArucoTimingSystem>().FirstOrDefault();
            }
        }

        private void Attach()
        {
            // Every instance gets them; ArucoTimingSystem only asks while it is the Primary.
            foreach (ArucoTimingSystem sys in ArucoSystems)
            {
                sys.CrossingHandler = OnCrossing;
                sys.ProvisionalLapHandler = OnProvisionalLap;
            }
        }

        private void ClearProvisionalLaps(Race race)
        {
            lock (sync)
            {
                provisionalDetections.Clear();
            }
        }

        private TimeSpan ValidationTime
        {
            get
            {
                float seconds = Primary?.ArucoSettings?.ValidationSeconds ?? 0;
                return seconds > 0 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;
            }
        }

        /// <summary>The pilot's valid laps, as ArucoLapDecisions sees them. Tag is the Lap.</summary>
        private ArucoLapEntry[] GetLapEntries(Race race, Pilot pilot)
        {
            return race.GetLaps(l => l.Pilot == pilot && l.Detection != null && l.Detection.Valid)
                .Select(ToEntry)
                .ToArray();
        }

        private ArucoLapEntry ToEntry(Lap lap)
        {
            Detection d = lap.Detection;
            bool setByHand = d.ValidityType != Detection.ValidityTypes.Auto;

            ArucoLapKind kind;
            if (d.TimingSystemType != TimingSystemType.Manual)
                kind = ArucoLapKind.Crossing;
            else if (provisionalDetections.Contains(d) && !setByHand)
                kind = ArucoLapKind.Provisional;
            else
                // Includes a provisional lap an operator has since set by hand: it no longer gives way.
                kind = ArucoLapKind.Manual;

            return new ArucoLapEntry(d.Time, kind, setByHand, lap);
        }

        private void OnCrossing(int frequency, DateTime time, Action emit)
        {
            lock (sync)
            {
                Race race = raceManager.CurrentRace;
                Pilot pilot = race?.GetPilotChannel(frequency)?.Pilot;

                if (race == null || !race.Running || !race.Type.HasLaps() || pilot == null)
                {
                    emit();
                    return;
                }

                ArucoCrossingDecision decision = ArucoLapDecisions.DecideCrossing(
                    time,
                    GetLapEntries(race, pilot),
                    race.GetHandicappedStart(pilot),
                    eventManager.Event.RaceStartIgnoreDetections,
                    ValidationTime,
                    Primary?.ArucoSettings?.CorrectFlickerLaps ?? false,
                    eventManager.Event.MinLapTime);

                switch (decision.Action)
                {
                    case ArucoCrossingAction.PassThrough:
                        emit();
                        return;

                    case ArucoCrossingAction.Drop:
                        Log("dropped " + Describe(pilot, time) + ", " + Seconds(time - decision.Reference) + " after " + decision.DropReason);
                        return;
                }

                if (decision.Replace != null)
                {
                    raceManager.DisqualifyLap((Lap)decision.Replace.Tag, Detection.ValidityTypes.Auto);
                    Log("flicker lap: kept " + Describe(pilot, time) + ", dropped " + decision.Replace.Time.ToString("HH:mm:ss.fff")
                        + " (" + Seconds(time - decision.Replace.Time) + " apart)");
                }

                foreach (ArucoLapEntry provisional in decision.DisqualifyProvisional)
                {
                    raceManager.DisqualifyLap((Lap)provisional.Tag, Detection.ValidityTypes.Auto);
                    Log("replaced provisional lap " + provisional.Time.ToString("HH:mm:ss.fff") + " with " + Describe(pilot, time));
                }

                emit();

                if (decision.RecalculateAfter)
                {
                    raceManager.RecalcuateLaps(pilot, race);
                }
            }
        }

        private bool TakesOverManualLaps
        {
            get
            {
                Race race = raceManager.CurrentRace;
                return ValidationTime > TimeSpan.Zero && race != null && race.Running && race.Type.HasLaps();
            }
        }

        /// <summary>
        /// A live manual lap (Add Lap shortcut, Alt + click, Add Lap Now), offered by
        /// RaceManager.AddProvisionalLap through ArucoTimingSystem. While an ArUco race is running
        /// it gives way to ArUco and true is returned, whether it was recorded or ignored; false
        /// leaves it to RaceManager.AddManualLap, so the lap is never lost.
        /// </summary>
        private bool OnProvisionalLap(int frequency, DateTime time)
        {
            if (!TakesOverManualLaps)
                return false;

            bool recorded = false;
            try
            {
                lock (sync)
                {
                    return AddProvisionalLap(frequency, time, ref recorded);
                }
            }
            catch (Exception ex)
            {
                // Fall back to the standard manual lap, unless the lap is already in.
                Logger.TimingLog?.LogException(this, ex);
                return recorded;
            }
        }

        /// <returns>True when the lap was recorded or ignored; false when it was not taken.</returns>
        private bool AddProvisionalLap(int frequency, DateTime time, ref bool recorded)
        {
            // Checked again under the lock: the race may have just ended.
            Race race = raceManager.CurrentRace;
            if (race == null || !race.Running || !race.Type.HasLaps())
                return false;

            PilotChannel pilotChannel = race.GetPilotChannel(frequency);
            Pilot pilot = pilotChannel?.Pilot;
            Channel channel = pilotChannel?.Channel;
            if (pilot == null || channel == null)
                return false;

            ArucoLapEntry blocking = ArucoLapDecisions.FindProvisionalBlocker(time, GetLapEntries(race, pilot), ValidationTime);
            if (blocking != null)
            {
                Log("ignored provisional lap " + Describe(pilot, time) + ", " + Seconds(time - blocking.Time)
                    + " after " + (blocking.Kind == ArucoLapKind.Provisional ? "a provisional lap" : "a crossing"));
                return true;
            }

            // As RaceManager.AddManualLap, but keeping the detection so it can be recognised later.
            Detection detection = new Detection(TimingSystemType.Manual, 0, pilot, channel, time, raceManager.GetCurrentLapNumber(pilot) + 1, true, 0);
            provisionalDetections.Add(detection);
            raceManager.AddLap(detection);
            recorded = true;
            raceManager.RecalcuateLaps(pilot, race);

            Log("Provisional lap " + Describe(pilot, time));
            return true;
        }

        private static string Describe(Pilot pilot, DateTime time)
        {
            return time.ToString("HH:mm:ss.fff") + " (" + pilot.Name + ")";
        }

        private static string Seconds(TimeSpan span)
        {
            return span.TotalSeconds.ToString("0.000") + "s";
        }

        private void Log(string text)
        {
            Logger.TimingLog?.Log(this, "[ArUco] " + text);
        }
    }
}
