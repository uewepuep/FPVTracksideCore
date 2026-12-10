using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Composition;
using Composition.Input;
using Composition.Layers;
using Composition.Nodes;
using ImageServer;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using RaceLib;
using RaceLib.Game;
using Sound;
using Tools;
using UI.Video;
using UI.Widgets;

namespace UI.Nodes
{
    public class ChannelNodeBase : AnimatedNode, IButtonNode
    {
        public delegate void ChannelNodeDelegate(ChannelNodeBase cn);

        public Pilot Pilot { get; private set; }

        public event MouseInputDelegate OnClick;
        public event Action OnCloseClick;
        public event Action OnCrashedOutClick;
        public event Action OnFullscreen;
        public event Action OnShowAll;

        public Channel Channel { get; private set; }

        public Node DisplayNode { get; private set; }
        public LapsNode LapsNode { get; private set; }
        public SplitsNode SplitsNode { get; private set; }

        public CloseNode CloseButton { get; private set; }

        public Color ChannelColor { get; private set; }

        private AnimatedRelativeNode pilotInfoContainer;
        private ChannelPilotNameNode pilotNameNode;
        private ImageNode pbBackground;
        private PBContainerNode PBNode;

        protected AnimatedRelativeNode resultContainer;
        private TextNode finalPosition;
        private TextNode raceSummary1;
        private TextNode raceSummary2;
        private TextNode channelInfo;
        
        private TextNode rssiNode;
        private TextNode sensitivityNode;
        private Node velocidroneGateContainer;
        private TextNode velocidroneGateNode;

        public EventManager EventManager { get; private set; }

        private ChangeAlphaTextNode recentPositionNode;
        private ChangeAlphaTextNode oldTTPositionNode;
        private ChangeAlphaTextNode behindTime;

        public int Position { get; set; }

        private GamePointsNode gamePoints;

        public TimeSpan PBTime { get { return PBNode.PBTimeNode.Time; } }

        public enum CrashState
        {
            AutoUp,
            ManualUp,

            AutoDown,
            ManualDown,
            
            Hidden,
            FullScreen,
        }

        public bool CrashedOut
        {
            get
            {
                switch (CrashedOutType)
                {
                    case CrashState.AutoDown:
                    case CrashState.ManualDown:
                        return true;

                    default:
                        return false;
                }
            }
        }

        public CrashState CrashedOutType { get; private set; }

        public bool Finished { get { return resultContainer.Visible; } }
           
        private ColorNode crashedOut;

        private bool needUpdatePosition;
        private Detection nextDetection;
        private bool needsLapRefresh;
        private bool needsSplitClear;

        private ColorNode goFlashBackground;
        private TextNode goFlashText;
        private DateTime? goFlashEnd;
        private static readonly TimeSpan GoFlashDuration = TimeSpan.FromSeconds(1.5);

        public event Action RequestReorder;
        public event Action OnPBChange;

        public const float LapLineHeight = 0.073f;

        public bool SingleRow { get; set; }
        
        private DateTime? playbackTime;

        public bool Replay
        {
            get
            {
                return playbackTime != null;
            }
        }

        public PilotProfileNode PilotProfile { get; set; }
        public bool ShowingPilotPhoto 
        { 
            get 
            { 
                if (PilotProfile == null || !PilotProfile.HasProfileImage)
                {
                    return false;
                }

                return PilotProfile.Alpha == 1;
            } 
        }

        public WidgetManagerNode WidgetManager { get; set; }

        public ChannelNodeBase(EventManager eventManager, Channel channel, Color channelColor)
        {
            EventManager = eventManager;
            CrashedOutType = CrashState.AutoUp;
            ChannelColor = channelColor;
            Channel = channel;
            Position = EventManager.GetMaxPilotsPerRace();

            EventManager.OnEventChange += EventManager_OnEventChange;
            EventManager.RaceManager.OnSplitDetection += RaceManager_OnSplitDetection;
            EventManager.RaceManager.OnLapDetected += RaceManager_OnLapDetected;
            EventManager.RaceManager.OnLapDisqualified += RaceManager_OnLapDisqualified;
            EventManager.RaceManager.OnPilotAdded += RaceManager_OnPilotChanged;
            EventManager.RaceManager.OnPilotRemoved += RaceManager_OnPilotChanged;
            EventManager.RaceManager.OnRaceEnd += RaceManager_OnRaceStateChanged;
            EventManager.RaceManager.OnRaceClear += RaceManager_OnRaceStateChanged;
            EventManager.RaceManager.OnRaceChanged += RaceManager_OnRaceStateChanged;
            EventManager.RaceManager.OnRaceReset += RaceManager_OnRaceStateChanged;
            EventManager.RaceManager.OnLapsRecalculated += RaceManager_OnLapsRecalculated;
            EventManager.LapRecordManager.OnNewPersonalBest += RecordManager_OnNewPersonalBest;
            EventManager.RaceManager.OnRaceResumed += RaceManager_OnRaceStateChanged;
            EventManager.GameManager.OnGamePointChanged += RaceManager_OnGamePoint;
            EventManager.RaceManager.OnPilotHandicapStart += RaceManager_OnPilotHandicapStart;
        }


        public override void Dispose()
        {
            EventManager.OnEventChange -= EventManager_OnEventChange;
            EventManager.RaceManager.OnSplitDetection -= RaceManager_OnSplitDetection;
            EventManager.RaceManager.OnLapDetected -= RaceManager_OnLapDetected;
            EventManager.RaceManager.OnLapDisqualified -= RaceManager_OnLapDisqualified;
            EventManager.RaceManager.OnPilotAdded -= RaceManager_OnPilotChanged;
            EventManager.RaceManager.OnPilotRemoved -= RaceManager_OnPilotChanged;
            EventManager.RaceManager.OnRaceEnd -= RaceManager_OnRaceStateChanged;
            EventManager.RaceManager.OnRaceClear -= RaceManager_OnRaceStateChanged;
            EventManager.RaceManager.OnRaceChanged -= RaceManager_OnRaceStateChanged;
            EventManager.RaceManager.OnRaceReset -= RaceManager_OnRaceStateChanged;
            EventManager.RaceManager.OnRaceResumed -= RaceManager_OnRaceStateChanged;
            EventManager.RaceManager.OnLapsRecalculated -= RaceManager_OnLapsRecalculated;
            EventManager.LapRecordManager.OnNewPersonalBest -= RecordManager_OnNewPersonalBest;
            EventManager.GameManager.OnGamePointChanged -= RaceManager_OnGamePoint;
            EventManager.RaceManager.OnPilotHandicapStart -= RaceManager_OnPilotHandicapStart;

            base.Dispose();
        }

        private void RecordManager_OnNewPersonalBest(Pilot p, int recordLapCount, Lap[] laps)
        {
            // Reminder, this needs refreshing even if its NOT the right pilot. As this pilot may have lost the record
            needUpdatePosition = true;
            needsLapRefresh = true;
        }

        private void RaceManager_OnLapsRecalculated(Race race)
        {
            needUpdatePosition = true; 
            needsLapRefresh = true;
        }

        private void RaceManager_OnRaceStateChanged(Race race)
        {
            needUpdatePosition = true; 
            needsLapRefresh = true; 
            needsSplitClear = true; 
            CrashedOutType = CrashState.AutoUp;
            if (race != null)
            {
                gamePoints.Visible = race.Event.EventType == EventTypes.Game;
            }
            else
            {
               gamePoints.Clear();
            }
        }

        private void RaceManager_OnPilotChanged(PilotChannel pc)
        {
            CrashedOutType = CrashState.AutoUp;
            needUpdatePosition = true;
        }

        private void RaceManager_OnPilotHandicapStart(Race race, Pilot pilot)
        {
            if (pilot == null || Pilot == null) return;
            if (pilot.ID != Pilot.ID) return;
            goFlashEnd = DateTime.Now + GoFlashDuration;
        }

        private void RaceManager_OnLapDisqualified(Lap lap)
        {
            needUpdatePosition = true;
        }

        private void RaceManager_OnLapDetected(Lap lap)
        {
            RaceManager_OnSplitDetection(lap.Detection);
            if (Pilot == lap.Pilot)
            {
                LapsNode.AddLap(lap);
            }
        }

        private void RaceManager_OnSplitDetection(Detection d)
        {
            needUpdatePosition = true; 
            nextDetection = d;
        }

        private void EventManager_OnEventChange()
        {
            needUpdatePosition = true; 
            needsLapRefresh = true;
            needsSplitClear = true;
            gamePoints.Clear();
        }
        private void RaceManager_OnGamePoint(GamePoint obj)
        {
            gamePoints.Points = EventManager.GameManager.GetCurrentGamePoints(Channel);
        }

        /// <summary>Show Velocidrone gate info on this pilot's channel. Only visible when Velocidrone timer is in use.</summary>
        public void SetVelocidroneGate(int gate, int lap)
        {
            if (velocidroneGateNode == null || velocidroneGateContainer == null) return;
            velocidroneGateNode.Text = $"Gate {gate}";
            velocidroneGateContainer.Visible = true;
        }

        /// <summary>Hide Velocidrone gate display (e.g. when race ends).</summary>
        public void ClearVelocidroneGate()
        {
            if (velocidroneGateContainer != null)
                velocidroneGateContainer.Visible = false;
        }

        public void SetCrashedOutType(CrashState type)
        {
            if (CrashedOutType == type)
                return;

            CrashedOutType = type;

            switch (type)
            {
                case CrashState.ManualDown:
                    EventManager.RaceManager.CrashedOut(Pilot, Channel, true);
                    break;

                case CrashState.AutoDown:
                    EventManager.RaceManager.CrashedOut(Pilot, Channel, false);
                    break;
                case CrashState.AutoUp:
                case CrashState.ManualUp:
                    EventManager.RaceManager.Recovered(Pilot, Channel);
                    break;
            }
        }

        protected virtual Node CreateDisplayNode()
        {
            ColorNode mainNode = new ColorNode(Theme.Current.PilotViewTheme.NoVideoBackground);
            mainNode.KeepAspectRatio = false;
            return mainNode;
        }

        public virtual void Init()
        {
            float pilotAlpha = Theme.Current.PilotViewTheme.PilotTitleAlpha / 255.0f;

            PilotProfile = new PilotProfileNode(ChannelColor, pilotAlpha);
            PilotProfile.Alpha = 0;
            PilotProfile.SetAnimatedVisibility(false);

            LapsNode = new LapsNode(EventManager);
            LapsNode.LapLines = 3;
            LapsNode.ChannelColor = ChannelColor;
            LapsNode.RelativeBounds = new RectangleF(0, 1 - (LapsNode.LapLines * LapLineHeight), 1, LapLineHeight * LapsNode.LapLines);

            DisplayNode = CreateDisplayNode();
            DisplayNode.AddChild(PilotProfile);

            AddChild(DisplayNode);
            AddChild(LapsNode);

            //WidgetManager = new WidgetManagerNode();
            //DisplayNode.AddChild(WidgetManager);

            if (ApplicationProfileSettings.Instance.ShowSplitTimes)
            {
                SplitsNode = new SplitsNode(EventManager);
                SplitsNode.RelativeBounds = new RectangleF(0, LapsNode.RelativeBounds.Y - LapLineHeight, 1, LapLineHeight);
                AddChild(SplitsNode);
            }

            pilotInfoContainer = new AnimatedRelativeNode();
            SetProfileVisible(PilotProfileOptions.Small);
            DisplayNode.AddChild(pilotInfoContainer);


            pilotNameNode = new ChannelPilotNameNode(EventManager, Channel, ChannelColor, pilotAlpha);
            pilotNameNode.RelativeBounds = new RectangleF(0, 0, 1, 0.65f);
            pilotInfoContainer.AddChild(pilotNameNode);

            channelInfo = new TextNode(Channel.UIDisplayName, Color.White);
            channelInfo.RelativeBounds = new RectangleF(0.0f, 0.01f, 0.99f, 0.1f);
            channelInfo.Alpha = pilotAlpha;
            channelInfo.Alignment = RectangleAlignment.TopRight;
            channelInfo.Style.Border = true;
            DisplayNode.AddChild(channelInfo);

            velocidroneGateNode = new TextNode("", Theme.Current.PilotViewTheme.PilotOverlayText.XNA);
            velocidroneGateNode.RelativeBounds = new RectangleF(0.05f, 0.1f, 0.9f, 0.8f);
            velocidroneGateNode.Alignment = RectangleAlignment.CenterLeft;
            velocidroneGateNode.Style.Border = true;

            velocidroneGateContainer = new ColorNode(new Color(0, 0, 0, 100));
            velocidroneGateContainer.RelativeBounds = new RectangleF(0f, 0.22f, 0.18f, 0.05f);
            velocidroneGateContainer.Visible = false;
            velocidroneGateContainer.AddChild(velocidroneGateNode);

            CloseButton = new CloseNode();
            CloseButton.Visible = false;
            AddChild(CloseButton);

            CloseButton.OnClick += (mie) => 
            {
                Close();
            };

            resultContainer = new AnimatedRelativeNode();
            resultContainer.Alpha = pilotAlpha;
            DisplayNode.AddChild(resultContainer);

            ColorNode resultBackground = new ColorNode(Theme.Current.PilotViewTheme.PilotOverlayPanel);
            resultContainer.AddChild(resultBackground);

            finalPosition = new TextNode("", Theme.Current.PilotViewTheme.PilotOverlayText.XNA);
            finalPosition.RelativeBounds = new RectangleF(0, 0, 1, 0.6f);
            finalPosition.Style.Bold = true;
            finalPosition.Alignment = RectangleAlignment.BottomCenter;

            RectangleF raceSummaryLocations = new RectangleF(0.0f, 0.55f, 1.0f, 0.145f);

            raceSummary1 = new TextNode("", Theme.Current.PilotViewTheme.PilotOverlayText.XNA);
            raceSummary1.RelativeBounds = raceSummaryLocations;
            raceSummary1.Alignment = RectangleAlignment.BottomCenter;

            raceSummaryLocations.Y += 0.15f;

            raceSummary2 = new TextNode("", Theme.Current.PilotViewTheme.PilotOverlayText.XNA);
            raceSummary2.RelativeBounds = raceSummaryLocations;
            raceSummary2.Alignment = RectangleAlignment.BottomCenter;

            sensitivityNode = new TextNode("", Theme.Current.PilotViewTheme.PilotOverlayText.XNA);
            sensitivityNode.RelativeBounds = new RectangleF(0.005f, 0.92f, 0.99f, 0.07f);
            sensitivityNode.Alignment = RectangleAlignment.BottomRight;

            rssiNode = new TextNode("", Theme.Current.PilotViewTheme.PilotOverlayText.XNA);
            rssiNode.RelativeBounds = sensitivityNode.RelativeBounds;
            rssiNode.Alignment = RectangleAlignment.BottomLeft;

            resultContainer.AddChild(finalPosition);
            resultContainer.AddChild(raceSummary1);
            resultContainer.AddChild(raceSummary2);
            resultContainer.AddChild(rssiNode);
            resultContainer.AddChild(sensitivityNode);
            resultContainer.Visible = false;

            pbBackground = new ColorNode(Theme.Current.PilotViewTheme.PBBackground);
            pbBackground.KeepAspectRatio = false;
            pbBackground.Alpha = pilotAlpha;
            pbBackground.RelativeBounds = new RectangleF(0.0f, pilotNameNode.RelativeBounds.Bottom, pilotNameNode.RelativeBounds.Width * 0.66f, 0.35f);
            pilotInfoContainer.AddChild(pbBackground);

            PBNode = new PBContainerNode(EventManager, Theme.Current.PilotViewTheme.PilotOverlayText.XNA, 1 / pbBackground.Alpha);
            PBNode.RelativeBounds = new RectangleF(0.1f, 0.05f, 0.8f, 0.95f);
            PBNode.PBTimeNode.OnNewPB += () => { OnPBChange?.Invoke(); };
            pbBackground.AddChild(PBNode);

            recentPositionNode = new ChangeAlphaTextNode("", Theme.Current.PilotViewTheme.PositionText.XNA);
            recentPositionNode.Alignment = RectangleAlignment.TopRight;
            recentPositionNode.Style.Bold = true;
            recentPositionNode.Style.Border = true;
            recentPositionNode.RelativeBounds = new RectangleF(0.6f, 0, 0.4f, 0.3f);
            recentPositionNode.FadeSeconds = ApplicationProfileSettings.Instance.ShowPositionDeltaTime;
            DisplayNode.AddChild(recentPositionNode);

            gamePoints = new GamePointsNode(Theme.Current.PilotViewTheme.PositionText.XNA);
            gamePoints.RelativeBounds = new RectangleF(0.775f, 0.8f, 0.2f, 0.2f);
            gamePoints.OnCtrlClick += () =>
            {
                EventManager.GameManager.RemoveGamePoint(Channel);
            };
            DisplayNode.AddChild(gamePoints);

            behindTime = new ChangeAlphaTextNode("", Theme.Current.PilotViewTheme.PositionText.XNA);
            behindTime.RelativeBounds = new RectangleF(0.7f, 0.25f, 0.3f, 0.07f);
            behindTime.Alignment = RectangleAlignment.TopRight;
            behindTime.FadeSeconds = ApplicationProfileSettings.Instance.ShowPositionDeltaTime;
            DisplayNode.AddChild(behindTime);

            oldTTPositionNode = new ChangeAlphaTextNode("", Theme.Current.PilotViewTheme.PositionText.XNA);
            oldTTPositionNode.RelativeBounds = new RectangleF(0.7f, behindTime.RelativeBounds.Bottom, 0.3f, 0.07f);
            oldTTPositionNode.Alignment = RectangleAlignment.TopRight;
            oldTTPositionNode.FadeSeconds = ApplicationProfileSettings.Instance.ShowPositionDeltaTime;
            DisplayNode.AddChild(oldTTPositionNode);

            crashedOut = new ColorNode(Theme.Current.PilotViewTheme.CrashedOut);
            crashedOut.KeepAspectRatio = false;
            crashedOut.Visible = false;
            DisplayNode.AddChild(crashedOut);

            goFlashBackground = new ColorNode(new Color(40, 220, 80));
            goFlashBackground.KeepAspectRatio = false;
            goFlashBackground.Visible = false;
            goFlashBackground.Alpha = 0;
            DisplayNode.AddChild(goFlashBackground);

            goFlashText = new TextNode("GO!", Color.White);
            goFlashText.Style.Bold = true;
            goFlashText.Style.Border = true;
            goFlashText.Alignment = RectangleAlignment.Center;
            goFlashText.RelativeBounds = new RectangleF(0.1f, 0.2f, 0.8f, 0.6f);
            goFlashText.Visible = false;
            goFlashText.Alpha = 0;
            DisplayNode.AddChild(goFlashText);

            DisplayNode.AddChild(velocidroneGateContainer);

            if (Theme.Current.Shadows)
                AddChild(new ShadowNode());

            SetPilot(null);

            SetBiggerInfo(true, true);
        }

        public bool AllowCrashedOut { get; set; } = true;

        public void Close()
        {
            if (!AllowCrashedOut || CrashedOut || Finished || EventManager.RaceManager.CanRunRace)
            {
                OnCloseClick?.Invoke();
                CrashedOutType = CrashState.ManualDown;
            }
            else
            {
                OnCrashedOutClick.Invoke();
                SetCrashedOutType(CrashState.ManualDown);
            }
        }

        public void SetPilot(Pilot pilot)
        {
            if (pilot != null)
            {
                Pilot eventManangerInstance = EventManager.GetPilot(pilot.ID);
                if (eventManangerInstance != null)
                {
                    pilot = eventManangerInstance;
                }
            }

            recentPositionNode.Text = "";
            Position = EventManager.GetMaxPilotsPerRace();
            LapsNode.ClearLaps();

            if (SplitsNode != null)
                SplitsNode.Clear();

            Pilot = pilot;

            pilotNameNode.SetPilot(Pilot);
            CrashedOutType = CrashState.AutoUp;


            LapsNode.SetPilot(Pilot);
            if (SplitsNode != null)
                SplitsNode.SetPilot(Pilot);

            PBNode.Pilot = Pilot;

            PilotProfile.SetPilot(Pilot);

            if (Pilot == null)
            {
                pbBackground.Visible = false;
                pilotNameNode.Visible = false;
            }
            else
            {
                pilotNameNode.Visible = true;
                UpdatePosition(null);

                // Make PB invisible if not in TT or Race.
                pbBackground.Visible = PBNode.HasPB;
            }

            if (EventManager.RaceManager.RaceType == EventTypes.Game)
            {
                int points = EventManager.GameManager.GetCurrentGamePoints(Channel);
                gamePoints.Points = points;
                gamePoints.Visible = true;
            }
            else
            {
                gamePoints.Clear();
                gamePoints.Visible = false;
            }

            RequestLayout();
        }

        public enum PilotProfileOptions
        {
            None, 
            Large,
            Small
        }

        private PilotProfileOptions pilotProfileOptions;

        public bool AlwaysSmallPilotProfile { get; set; }

        public void SetProfileVisible(PilotProfileOptions options, bool force = false)
        {
            bool snap = false;

            PilotProfile.EnsureLoaded();

            if (!force && options != PilotProfileOptions.None)
            {
                if (ApplicationProfileSettings.Instance.AlwaysSmallPilotProfile || AlwaysSmallPilotProfile)
                {
                    options = PilotProfileOptions.Small;
                    snap = true;
                }
            }

            pilotProfileOptions = options;

            // Don't do the small option if we're not a video node.
            if (GetType() == typeof(ChannelNodeBase))
            {
                options = PilotProfileOptions.Large;
                snap = true;
            }

            if (!PilotProfile.HasProfileImage)
            {
                options = PilotProfileOptions.None;
                snap = true;
            }

            switch (options)
            {
                case PilotProfileOptions.None:
                    pilotInfoContainer.RelativeBounds = new RectangleF(0, 0.03f, 0.4f, 0.185f);
                    PilotProfile.SetAnimatedVisibility(false);
                    
                    PilotProfile.RepeatVideo = false;
                    PilotProfile.EnableMask = false;
                    break;

                case PilotProfileOptions.Small:
                    PilotProfile.ProfileImageContainer.RelativeBounds = new RectangleF(0, 0.03f, 0.12f, 0.185f);
                    pilotInfoContainer.RelativeBounds = new RectangleF(PilotProfile.ProfileImageContainer.RelativeBounds.Right, 0.03f, 0.4f, 0.185f);
                    PilotProfile.SetAnimatedVisibility(true);
                    
                    PilotProfile.RepeatVideo = false;
                    PilotProfile.EnableMask = false;
                    break;

                case PilotProfileOptions.Large:
                    pilotInfoContainer.RelativeBounds = new RectangleF(0, 0.03f, 0.4f, 0.185f);
                    PilotProfile.SetAnimatedVisibility(true);

                    PilotProfile.ProfileImageContainer.RelativeBounds = new RectangleF(0, 0, 1, 1);
                    PilotProfile.RepeatVideo = ApplicationProfileSettings.Instance.PilotProfileRepeatVideo;
                    
                    PilotProfile.EnableMask = true;
                    break;
            }

            if (snap)
            {
                pilotInfoContainer.Snap();
                PilotProfile.Snap();
            }
        }

        public virtual void SetLapsVisible(bool visible)
        {
            LapsNode.Visible = visible && EventManager.RaceManager.RaceType.HasLaps();
        }

        public void SetResult(int position, bool dnf, TimeSpan behind, Pilot behindWho)
        {
            finalPosition.Text = position.ToStringPosition();

            if (EventManager.ResultManager.PointsSettings.DNFForUnfinishedRaces && dnf)
            {
                finalPosition.Text = "DNF";
            }

            raceSummary1.Text = "";
            raceSummary2.Text = "";
            sensitivityNode.Text = "Sens: " + Pilot.TimingSensitivityPercent + "%";
            rssiNode.Text = "";

            Race race = EventManager.RaceManager.CurrentRace;
            if (race != null)
            {
                Lap[] laps = race.GetValidLapsInRace(Pilot);

                if (laps.Any())
                {
                    Lap best = laps.OrderBy(l => l.Length).First();

                    Lap[] pbLaps = laps.BestConsecutive(EventManager.Event.PBLaps).ToArray();

                    if (race.Type == EventTypes.TimeTrial)
                    {
                        laps = laps.BestConsecutive(EventManager.Event.Laps).ToArray();
                    }

                    if (laps.Any() && !dnf)
                    {
                        TimeSpan totalTime = laps.TotalTime();
                        string preText = "";

                        switch (race.Type)
                        {
                            case EventTypes.Race:
                                Lap holeShot = race.GetHoleshot(Pilot);
                                if (holeShot != null)
                                {
                                    totalTime += holeShot.Length;
                                }
                                preText = "Finished";
                                break;
                            default:
                                if (laps.Length == 1)
                                {
                                    preText = laps.Length + " lap";
                                }
                                else
                                {
                                    preText = laps.Length + " laps";
                                }
                                break;
                        }

                        raceSummary1.Text += preText + " in " + totalTime.ToStringRaceTime() + " - ";
                    }

                    if (EventManager.Event.PBLaps == 1 || EventManager.Event.Laps == EventManager.Event.PBLaps)
                    {
                        raceSummary1.Text += "Fastest lap " + best.Length.ToStringRaceTime();
                    }
                    else
                    {
                        raceSummary1.Text += EventManager.Event.PBLaps + " laps in " + pbLaps.TotalTime().ToStringRaceTime();
                    }

                    if (EventManager.SpeedRecordManager.DistanceManager.HasDistance)
                    {
                        IEnumerable<Split> splits = race.GetSplits(Pilot);
                        IEnumerable<float> speeds = EventManager.SpeedRecordManager.GetSpeeds(splits);
                        if (speeds.Any())
                        {
                            float maxSpeed = speeds.Max();
                            if (maxSpeed > 0)
                            {
                                raceSummary1.Text += " - " + EventManager.SpeedRecordManager.SpeedToString(maxSpeed, ApplicationProfileSettings.Instance.Units);
                            }
                        }
                    }

                    if (behind != TimeSpan.Zero && behindWho != null && !dnf)
                    {
                        raceSummary2.Text += "+" + behind.ToStringRaceTime() + " behind " + behindWho.Name + ". ";
                    }

                    if (race.Type == EventTypes.TimeTrial && !dnf)
                    {
                        int? pastPosition = EventManager.LapRecordManager.GetPastPosition(Pilot, EventManager.Event.Laps);
                        if (pastPosition != null)
                        {
                            int diff = pastPosition.Value - position;
                            char sign = diff.ToCharSign();

                            if (diff != 0)
                            {
                                raceSummary2.Text += " Position Δ (" + sign + Math.Abs(diff) + ")";
                            }
                        }
                    }

                    IEnumerable<Detection> detections = race.GetLaps(l => l.Pilot == Pilot).Select(l => l.Detection);
                    if (detections.Any())
                    {
                        double averagePower = detections.Select(d => d.Peak).Average();
                        rssiNode.Text += "RSSI: " + ((int)averagePower).ToString();
                    }
                }
            }

            resultContainer.Visible = true;
        }

        public void ClearResult()
        {
            if (resultContainer.Visible)
            {
                resultContainer.Visible = false;
                finalPosition.Text = "";
                raceSummary1.Text = "";
                raceSummary2.Text = "";
            }
        }

        public override bool OnMouseInput(MouseInputEvent mouseInputEvent)
        {
            if (base.OnMouseInput(mouseInputEvent))
            {
                return true;
            }

            if (mouseInputEvent.ButtonState == ButtonStates.Released && 
                CompositorLayer.InputEventFactory.AreAltKeysDown() && 
                CompositorLayer.InputEventFactory.AreControlKeysDown() &&
                mouseInputEvent.Button == MouseButtons.Left)
            {
                OnFullscreen?.Invoke();
                return true;
            }

            if (mouseInputEvent.ButtonState == ButtonStates.Released && CompositorLayer.InputEventFactory.AreAltKeysDown() && mouseInputEvent.Button == MouseButtons.Left)
            {
                DateTime time = DateTime.Now;

                if (playbackTime.HasValue)
                {
                    time = playbackTime.Value;
                }

                if (EventManager.RaceManager.RaceType.HasLaps())
                {
                    if (playbackTime.HasValue)
                    {
                        EventManager.RaceManager.AddManualLap(Pilot, time);
                    }
                    else
                    {
                        EventManager.RaceManager.AddProvisionalLap(Pilot, time);
                    }
                }
                else
                {
                    EventManager.GameManager.AddGamePoint(Pilot, Channel, time);
                }
                return true;
            }

            if (mouseInputEvent.ButtonState == ButtonStates.Released)
            {
                OnClick?.Invoke(mouseInputEvent);
            }

            if (mouseInputEvent is MouseInputEnterEvent && Pilot != null)
            {
                CloseButton.Visible = true;
            }

            if (mouseInputEvent is MouseInputLeaveEvent)
            {
                CloseButton.Visible = false;
            }

            if (mouseInputEvent.Button == MouseButtons.Right && mouseInputEvent.ButtonState == ButtonStates.Released)
            {
                if (Pilot != null)
                {
                    MouseMenu mm = new MouseMenu(this);
                    mm.AddItem("Read Name / Channel", () => { SoundManager.Instance.PilotChannel(Pilot, Channel); });
                    mm.AddItem("Hurry Up", () => { SoundManager.Instance.HurryUp(Pilot); });

                    mm.AddItem("Edit Pilot", () =>
                    {
                        PilotEditor editor = new PilotEditor(EventManager, new Pilot[] { Pilot });
                        GetLayer<PopupLayer>().Popup(editor);
                    });

                    if (!EventManager.RaceManager.RaceRunning && !EventManager.RaceManager.RaceFinished)
                    {
                        mm.AddItem("Remove Pilot", () => { EventManager.RaceManager.RemovePilotFromCurrentRace(Pilot); });
                        mm.AddSubmenu("Change Channel", (c) => 
                        { 
                            EventManager.RaceManager.ChangeChannel(c, Pilot); 
                        }, EventManager.RaceManager.FreeChannels.ToArray());
                    }
                    else
                    {
                        mm.AddItem("Crashed Out", () =>
                        {
                            Close();
                        });

                        mm.AddItem("Show All Pilots", () =>
                        {
                            OnShowAll?.Invoke();
                        });
                    }

                    mm.AddItem("Full screen", () =>
                    {
                        OnFullscreen?.Invoke();
                    });

                    Race r = EventManager.RaceManager.CurrentRace;
                    if (r != null)
                    {
                        if (r.Ended)
                        {
                            mm.AddItem("Announce Race Results", () => { SoundManager.Instance.AnnounceResults(r); });
                        }
                        else
                        {
                            mm.AddItem("Announce Race / Pilots", () => { SoundManager.Instance.AnnounceRace(r, true); });
                            mm.AddItem("Hurry Up Everyone", () => { SoundManager.Instance.HurryUpEveryone(); });
                        }
                    }
                    mm.Show(mouseInputEvent);
                }

                return true;
            }

            if (mouseInputEvent.ButtonState == ButtonStates.Pressed && mouseInputEvent.Button == MouseButtons.Left)
            {
                if (PilotProfile.Contains(mouseInputEvent.Position) && PilotProfile.Visible)
                {
                    switch (pilotProfileOptions)
                    {
                        case PilotProfileOptions.Large:
                            SetProfileVisible(PilotProfileOptions.Small, true);
                            break;
                        case PilotProfileOptions.Small:
                            SetProfileVisible(PilotProfileOptions.Large, true);
                            break;
                    }
                }

                return true;
            }
            return false;
        }

        public override void Update(GameTime gameTime)
        {
            if (needUpdatePosition)
            {
                pbBackground.Visible = PBNode.HasPB && Pilot != null;
                UpdatePosition(nextDetection);
                needUpdatePosition = false;
                nextDetection = null;
            }

            if (needsLapRefresh)
            {
                LapsNode.RefreshData();
                needsLapRefresh = false;
            }

            if (needsSplitClear)
            {
                if (SplitsNode != null)
                    SplitsNode.Clear();
                needsSplitClear = false;
            }

            // udpdate crashed out visible
            crashedOut.Visible = CrashedOut && !resultContainer.Visible;

            UpdateGoFlash();

            base.Update(gameTime);
        }

        private void UpdateGoFlash()
        {
            if (goFlashBackground == null || goFlashText == null) return;

            if (!goFlashEnd.HasValue)
            {
                if (goFlashBackground.Visible)
                {
                    goFlashBackground.Visible = false;
                    goFlashText.Visible = false;
                }
                return;
            }

            TimeSpan remaining = goFlashEnd.Value - DateTime.Now;
            if (remaining <= TimeSpan.Zero)
            {
                goFlashEnd = null;
                goFlashBackground.Visible = false;
                goFlashText.Visible = false;
                return;
            }

            float t = (float)(remaining.TotalSeconds / GoFlashDuration.TotalSeconds);
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;

            goFlashBackground.Visible = true;
            goFlashText.Visible = true;
            goFlashBackground.Alpha = 0.55f * t;
            goFlashText.Alpha = t;
        }


        public void UpdatePosition(Detection detection)
        {
            if (Replay)
                return;

            int oldPosition = Position;

            bool newDetection = false;
            bool holeshot = false;
            if (detection != null)
            {
                newDetection = detection.Pilot == Pilot;
                holeshot = detection.IsHoleshot;
            }

            bool hasFinished = false;
            Race race = EventManager.RaceManager.CurrentRace;

            if (Pilot != null && race != null && (EventManager.RaceManager.RaceType.HasResult()))
            {
                int position;
                TimeSpan behind;
                Pilot behindWho;

                bool showPosition;

                if (EventManager.RaceManager.RaceType == EventTypes.TimeTrial)
                {
                    showPosition = EventManager.LapRecordManager.GetPosition(Pilot, EventManager.Event.Laps, out position, out behindWho, out behind);

                    if (detection != null)
                    {
                        if (!detection.IsLapEnd)
                            showPosition = false;
                    }
                }
                else
                {
                    showPosition = race.GetTrackPosition(Pilot, out position, out behindWho, out behind);
                }

                if (Pilot.HasFinished(EventManager))
                {
                    hasFinished = true;
                    bool dnf = EventManager.ResultManager.DNFed(race, Pilot);
                    SetResult(position, dnf, behind, behindWho);
                }
                else if (newDetection)
                {
                    if (showPosition)
                    {
                        if (!ApplicationProfileSettings.Instance.AlwaysShowPosition)
                        {
                            recentPositionNode.SetTextAlpha(position.ToStringPosition());
                            recentPositionNode.Normal = 0;
                        }

                        if (behind != TimeSpan.Zero)
                        {
                            behindTime.SetTextAlpha("+" + behind.ToStringRaceTime());
                        }

                        if (EventManager.Event.EventType == EventTypes.TimeTrial)
                        {
                            int? oldPos = EventManager.LapRecordManager.GetPastPosition(Pilot, EventManager.Event.Laps);
                            if (oldPos != null) 
                            {
                                int diff = oldPos.Value - position;
                                if (diff > 0) 
                                { 
                                    oldTTPositionNode.SetTextAlpha("Δ(+" + diff + ")");
                                }
                            }
                        }
                    }
                }
                Position = position;

                if (ApplicationProfileSettings.Instance.AlwaysShowPosition)
                {
                    if (race.Started && !hasFinished)
                    {
                        recentPositionNode.Text = position.ToStringPosition();
                    }
                    else
                    {
                        recentPositionNode.Text = "";
                    }
                    recentPositionNode.Normal = 1;
                }
            }
            else
            {
                Position = EventManager.GetMaxPilotsPerRace();
            }

            if (!hasFinished)
            {
                ClearResult();
            }

            if (oldPosition != Position)
            {
                if (holeshot)
                {
                    if (ApplicationProfileSettings.Instance.ReOrderAtHoleshot)
                    {
                        RequestReorder?.Invoke();
                    }
                    else
                    {
                        // Treat it as if we didn't change position at all
                        Position = oldPosition;
                    }
                }
                else
                {
                    RequestReorder?.Invoke();
                }
            }
        }

        public override string ToString()
        {
            if (Pilot != null)
            {
                return Pilot.Name + " (P " + Position + ", PB" + PBTime.TotalSeconds + ", F " + Channel.Frequency;
            }

            return base.ToString();
        }

        public override Rectangle? CanDrop(MouseInputEvent finalInputEvent, Node node)
        {
            ChannelPilotNameNode otherPilotNameNode = node as ChannelPilotNameNode;
            if (otherPilotNameNode != null)
                return Bounds;
            
            IPilot pilotNode = node as IPilot;
            if (pilotNode != null)
                return Bounds;

            return base.CanDrop(finalInputEvent, node);
        }

        public override bool OnDrop(MouseInputEvent finalInputEvent, Node node)
        {
            if (EventManager.RaceManager.CanRunRace)
            {
                ChannelPilotNameNode otherPilotNameNode = node as ChannelPilotNameNode;
                if (otherPilotNameNode != null && otherPilotNameNode != pilotNameNode)
                {
                    Pilot other = otherPilotNameNode.Pilot;
                    EventManager.RaceManager.SwapPilots(other, Channel, EventManager.RaceManager.CurrentRace);
                    return true;
                }
                IPilot pilotNode = node as IPilot;
                if (pilotNode != null)
                {

                    EventManager.RaceManager.RemovePilotFromCurrentRace(Pilot);
                    EventManager.RaceManager.AddPilot(Channel, pilotNode.Pilot);
                    return true;
                }
            }

            return base.OnDrop(finalInputEvent, node);
        }

        public void SetPlaybackTime(DateTime time)
        {
            playbackTime = time;

            Race current = EventManager.RaceManager.CurrentRace;
            if (current != null && current.Type.HasPoints())
            {
                Lap l = current.GetLastValidLap(Pilot);
                if (l != null && Pilot.HasFinished(EventManager))
                {
                    resultContainer.Visible = l.Detection.Time < playbackTime.Value && l.Number >= current.TargetLaps;
                }
                else
                {
                    resultContainer.Visible = false;
                }
            }
            else
            {
                resultContainer.Visible = false;
            }

            LapsNode.SetPlaybackTime(time);

            int points = EventManager.GameManager.GetGamePoints(current, Channel, time);
            gamePoints.Points = points;
        }

        public virtual void SetBiggerInfo(bool biggerChannel, bool biggerResults)
        {
            if (biggerChannel)
            {
                channelInfo.RelativeBounds = new RectangleF(0.0f, 0.01f, 0.99f, 0.12f);
            }
            else
            {
                channelInfo.RelativeBounds = new RectangleF(0.0f, 0.01f, 0.99f, 0.05f);
            }

            if (biggerResults)
            {
                resultContainer.RelativeBounds = new RectangleF(0, 0.25f, 1, 0.5f);
            }
            else
            {
                resultContainer.RelativeBounds = new RectangleF(0, 0.3f, 1, 0.4f);
            }
        }
    }

    public class ChannelPilotNameNode : ColorNode, IPilot
    {
        public Pilot Pilot { get; set; }
        public Channel Channel { get; private set; }

        private TextNode pilotName;

        private EventManager eventManager;

        public ChannelPilotNameNode(EventManager eventManager, Channel channel, Color channelColor, float pilotAlpha)
            :base(Theme.Current.PilotViewTheme.PilotNameBackground)
        {
            this.eventManager = eventManager;
            Channel = channel;
            KeepAspectRatio = false;
            Alpha = pilotAlpha;
            Tint = channelColor;

            pilotName = new TextNode("", Theme.Current.PilotViewTheme.PilotOverlayText.XNA);
            pilotName.RelativeBounds = new RectangleF(0, 0.15f, 0.87f, 0.7f);
            pilotName.Alpha = 1 / Alpha;
            pilotName.Style.Border = true;
            AddChild(pilotName);
        }

        public void SetPilot(Pilot p)
        {
            Pilot = p;

            if (Pilot == null)
            {
                pilotName.Text = "";
            }
            else
            {
                pilotName.Text = p.Name;
            }
        }

        public void SetText(string text)
        {
            pilotName.Text = text;
        }

        public override bool OnMouseInput(MouseInputEvent mouseInputEvent)
        {
            if (eventManager != null)
            {
                if (mouseInputEvent.Button == MouseButtons.Left && mouseInputEvent.ButtonState == ButtonStates.Pressed && eventManager.RaceManager.CanRunRace)
                {
                    GetLayer<DragLayer>()?.RegisterDrag(this, mouseInputEvent);
                }
            }

            return base.OnMouseInput(mouseInputEvent);
        }
    }
}
