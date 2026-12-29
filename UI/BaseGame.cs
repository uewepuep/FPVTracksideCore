using Composition;
using Composition.Input;
using Composition.Layers;
using Composition.Nodes;
using ImageServer;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using RaceLib;
using Sound;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Timing;
using Timing.ImmersionRC;
using Tools;
using UI;
using UI.Nodes;
using UI.Nodes.Rounds;
using UI.Video;
using Webb;

namespace UI
{
    public class BaseGame : LayerStackGameBackgroundThread
    {
        protected virtual string DefaultTheme => "FPVTrackside";

        protected EventLayer eventLayer;

        protected LoadingLayer loadingLayer;

        private Mutex mutex;
        private bool mutexAcquired;

        private bool hasEverShownEventSelector;

        public Texture2D Banner { get; protected set; }

        public WorkQueue Background { get; private set; }

        private AlreadyRunningLayer alreadyRunning;

        public DirectoryInfo Log { get; private set; }
        public DirectoryInfo Data { get; private set; }
        public DirectoryInfo Themes { get; private set; }
        public DirectoryInfo Video { get; private set; }
        public DirectoryInfo Pilots { get; private set; }
        public DirectoryInfo Patreons { get; private set; }
        public DirectoryInfo HTTPFiles { get; private set; }

        public Tools.Profile Profile { get; private set; }

        public BaseGame(PlatformTools platformTools)
            :base(platformTools)
        {
            IOTools.WorkingDirectory = platformTools.WorkingDirectory;

            InactiveSleepTime = new TimeSpan(0);

            Background = new WorkQueue("Game Background");

            hasEverShownEventSelector = false;
            mutex = new Mutex(false, "FPVTrackside - uewepuep");

            Log = CreateDirectory(platformTools.WorkingDirectory, "log");
            Data = CreateDirectory(platformTools.WorkingDirectory, "data");
            Themes = CreateDirectory(platformTools.WorkingDirectory, "themes");
            Video = CreateDirectory(platformTools.WorkingDirectory, "video");
            Pilots = CreateDirectory(platformTools.WorkingDirectory, "pilots");
            Patreons = CreateDirectory(platformTools.WorkingDirectory, "patreons");
            HTTPFiles = CreateDirectory(platformTools.WorkingDirectory, "httpfiles");

            Content.RootDirectory = "Content";
            IsFixedTimeStep = false;
            Window.Title = Assembly.GetEntryAssembly().GetName().Name + " - " + Assembly.GetEntryAssembly().GetName().Version;

            Logger.Init(Log);


            FileInfo[] oldConfigs = Data.GetFiles("*.xml").Where(r => !r.Name.EndsWith("GeneralSettings.xml")).ToArray();
            if (oldConfigs.Any())
            {
                if (Data.GetDirectories().Any(d => d.Name == "default"))
                {
                    foreach (FileInfo xml in oldConfigs) 
                    { 
                        string newName = Path.Combine(Data.FullName, "default",xml.Name);

                        if (!File.Exists(newName))
                        {
                            xml.MoveTo(newName);
                        }
                        else
                        {
                            xml.Delete();
                        }
                    }
                }
            }
        }

        private DirectoryInfo CreateDirectory(DirectoryInfo working, string directory)
        {
            string fullPath = Path.Combine(working.FullName, directory);
            DirectoryInfo di = new DirectoryInfo(fullPath);
            if (!di.Exists)
            {
                di.Create();
            }
            return di;
        }


        protected override void Dispose(bool disposing)
        {
            Logger.UI.Log(this, this.ToString(), "Dispose");

            Background.Dispose();

            try
            {
                base.Dispose(disposing);
            }
            catch (Exception ex)
            {
                // MonoGame bug: Effect.Dispose can throw NullReferenceException during GraphicsDevice cleanup
                Logger.UI.LogException(this, ex);
            }

            Tools.Logger.CleanUp();

            if (mutexAcquired)
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                }
                mutex.Dispose();
            }
        }

        protected virtual void InitializeProfileSettings(Profile profile)
        {
            ApplicationProfileSettings.Initialize(profile);
        }

        protected override void Initialize()
        {
            GeneralSettings.Initialise();

            Profile = new Profile(PlatformTools.WorkingDirectory, GeneralSettings.Instance.Profile);
            InitializeProfileSettings(Profile);

            // ShownDecimalPlaces is [NeedsRestart], so a single startup-time copy
            // into SpeechParameters is enough for every TTS call site.
            SpeechParameters.DecimalPlaces = ApplicationProfileSettings.Instance.ShownDecimalPlaces;

            if (!ApplicationProfileSettings.Instance.UseDirectX9)
            {
                GraphicsDeviceManager.GraphicsProfile = GraphicsProfile.HiDef;
            }
            GraphicsDeviceManager.SynchronizeWithVerticalRetrace = ApplicationProfileSettings.Instance.VSync;
            GraphicsDeviceManager.PreferMultiSampling = ApplicationProfileSettings.Instance.AntiAliasing;
            GraphicsDeviceManager.ApplyChanges();

            Window.Position = new Point(Math.Max(Window.Position.X, 0), Math.Max(Window.Position.Y, 0));

            base.Initialize();
        }

        protected override void LoadContent()
        {
            Logger.UI.Log(this, this.Window.Title, "LoadContent");

            base.LoadContent();

            if (Theme.Current == null)
            {
                Logger.UI.Log(this, "No themes could be loaded - unable to continue startup.");
                Exit();
                return;
            }

            float inversScale = ApplicationProfileSettings.Instance.InverseResolutionScalePercent / 100.0f;
            if (inversScale > 0)
            {
                LayerStack.Scale = 1 / inversScale;
            }

            ClearColor = Theme.Current.Background.XNA;

            Banner = TextureHelper.GetEmbeddedTexture(GraphicsDevice, System.Reflection.Assembly.GetAssembly(typeof(BaseGame)), @"UI.img.banner.png");

            BackgroundLayer backgroundLayer = new BackgroundLayer(GraphicsDevice, Theme.Current.Background);
            backgroundLayer.BackgroundNode.Alignment = RectangleAlignment.TopLeft;
            LayerStack.Add(backgroundLayer);

            loadingLayer = new LoadingLayer(GraphicsDevice);
            loadingLayer.BlockOnLoading = true;

            PopupLayer popupLayer = new PopupLayer(GraphicsDevice, Theme.Current.Editor.Background.XNA, Theme.Current.Editor.Foreground.XNA, Theme.Current.Hover.XNA, Theme.Current.Editor.Text.XNA);
            Popuper.PopupProvider = popupLayer;

            MenuLayer menuLayer = new MenuLayer(GraphicsDevice, Theme.Current.MenuBackground.XNA, Theme.Current.Hover.XNA, Theme.Current.MenuText.XNA, Theme.Current.MenuTextInactive.XNA, Theme.Current.ScrollBar.XNA);
            DragLayer dragLayer = new DragLayer(GraphicsDevice);

            LayerStack.Add(popupLayer);
            LayerStack.Add(menuLayer);
            LayerStack.Add(dragLayer);
            LayerStack.Add(loadingLayer);

#if DEBUG
            LayerStack.Add(new TestLayer(GraphicsDevice, popupLayer));
#endif
            bool waitingOnMutex;
            try
            {
                mutexAcquired = mutex.WaitOne(TimeSpan.Zero);
                waitingOnMutex = !mutexAcquired;
            }
            catch
            {
                waitingOnMutex = true;
            }

            if (waitingOnMutex)
            {
                alreadyRunning = new AlreadyRunningLayer(GraphicsDevice, mutex);
                LayerStack.Add(alreadyRunning);
            }

            int frameRate = Math.Min(1000, Math.Max(1, ApplicationProfileSettings.Instance.FrameRateLimit));
            TargetElapsedTime = TimeSpan.FromSeconds(1f / frameRate);
            IsFixedTimeStep = true;

            loadingLayer.WorkQueue.Enqueue("Database Upgrade", DatabaseUpgrade);

            loadingLayer.WorkQueue.Enqueue("Load Translations", LoadTranslations);
            loadingLayer.WorkQueue.Enqueue("Startup", Startup);
        }

        private void DatabaseUpgrade()
        {
            using (IDatabase db = DatabaseFactory.Open(Guid.Empty))
            {
                Logger.AllLog.LogCall(this, db.Version);
            }
        }

        public virtual void Startup()
        {
            if (ApplicationProfileSettings.Instance.ShowWelcomeScreen && !hasEverShownEventSelector)
            {
                ShowWelcomeSetup();
            }
            else
            {
                ShowEventSelector();
            }
        }

        public void LoadTranslations()
        {
            Translator[] translators = TranslatorFactory.Load().ToArray();

            // Translation sweep: FPVTRACKSIDE_TRANSLATION_SWEEP=1 records every key the app asks for that the file is missing
            Translator english = translators.FirstOrDefault(t => t.Language == "English");
            if (english != null && Environment.GetEnvironmentVariable("FPVTRACKSIDE_TRANSLATION_SWEEP") == "1")
            {
                Translator.RecordMissing(english.ItemNames, Path.Combine(IOTools.WorkingDirectory.FullName, "TranslationsMissing.tsv"));
            }

            Translator t = translators.FirstOrDefault(t => t.Language == ApplicationProfileSettings.Instance.Language);
            if (t != null)
            {
                // Don't load the english translator, it's already english.
                if (t.Language == "English")
                {
                    Translator.ClearPrimary();
                }
                else
                {
                    t.MakePrimary();
                }
            }
        }


        public virtual void ShowEventSelector()
        {
            EventSelectorLayer eventSelector = LayerStack.GetLayer<EventSelectorLayer>();
            if (eventSelector != null)
            {
                eventSelector.Dispose();
            }

            Logger.UI.LogCall(this);
            hasEverShownEventSelector = true;
            eventSelector = new EventSelectorLayer(GraphicsDevice, CreateEventSelectorEditor());

            LayerStack.AddAbove<BackgroundLayer>(eventSelector);
            eventSelector.OnOK += EventSelected;

            if (ApplicationProfileSettings.Instance.HTTPServer)
            {
                eventSelector.StartWebServer(PlatformTools);
            }
        }

        protected virtual EventSelectorEditor CreateEventSelectorEditor()
        {
            return new EventSelectorEditor(Banner, Profile);
        }

        public virtual void ShowWelcomeSetup()
        {
            Logger.UI.LogCall(this);

            Profile profile = new Profile(PlatformTools.WorkingDirectory, GeneralSettings.Instance.Profile);

            CompositorLayer welcomeLayer = new CompositorLayer(GraphicsDevice);
            WelcomeSetupNode welcomeSetupNode = new WelcomeSetupNode(Banner, profile);
            welcomeSetupNode.OnOK += () =>
            {
                if (welcomeLayer != null)
                {
                    LayerStack.Remove(welcomeLayer);
                    welcomeLayer.Dispose();
                    welcomeLayer = null;
                }
                ShowEventSelector();
            };
            welcomeSetupNode.Restart += Restart;
            welcomeLayer.Root.AddChild(welcomeSetupNode);

            LayerStack.AddAbove<BackgroundLayer>(welcomeLayer);
        }

        public virtual void EventSelected(BaseObjectEditorNode<SimpleEvent> ed)
        {
            EventSelectorEditor editor = ed as EventSelectorEditor;

            Logger.UI.LogCall(this, editor.Selected);

            SimpleEvent selected = editor.Selected;

            if (selected == null)
                selected = editor.Objects.FirstOrDefault();

            if (selected == null)
                return;

            StartEvent(selected.ID, editor.Profile);
        }

        public void Restart(Event evvent)
        {
            Restart();

            if (evvent != null)
            {
                PlatformTools.Invoke(() =>
                {
                    if (loadingLayer != null)
                    {
                        loadingLayer.WorkQueue.Enqueue("Setting Event", () =>
                        {
                            EventSelectorLayer eventSelectorLayer = LayerStack.GetLayer<EventSelectorLayer>();
                            if (eventSelectorLayer != null)
                            {
                                eventSelectorLayer.Dispose();
                                StartEvent(evvent.ID, eventSelectorLayer.Editor.Profile);
                            }
                        });
                    }
                });
            }
        }

        protected virtual EventManager CreateEventMananger(Profile profile)
        {
            return new VideoEventManager(profile); ;
        }


        private void StartEvent(Guid eventId, Profile profile)
        {
            loadingLayer.BlockOnLoading = true;

            BackgroundLayer backgroundLayer = LayerStack.GetLayer<BackgroundLayer>();
            EventManager eventManager = CreateEventMananger(profile);

            WorkSet startEventWorkSet = new WorkSet();
            startEventWorkSet.OnError += ErrorLoadingEvent;

            eventManager.LoadEvent(startEventWorkSet, loadingLayer.WorkQueue, eventId);

            // Load races BEFORE sync. Sync systems need to assume this..
            eventManager.LoadRaces(startEventWorkSet, loadingLayer.WorkQueue);

            loadingLayer.WorkQueue.Enqueue(startEventWorkSet, "On Start Event", () =>
            {
                OnStartEvent(eventManager, eventManager.Event);
            });

            loadingLayer.WorkQueue.Enqueue(startEventWorkSet, "Loading Settings", () =>
            {
                // Re-init the following settings so settings windows can reload event to reload settings.
                InitializeProfileSettings(Profile);
            });

            loadingLayer.WorkQueue.Enqueue(startEventWorkSet, "Loading Theme", () =>
            {
                Theme.Initialise(GraphicsDevice, PlatformTools.WorkingDirectory, DefaultTheme);

                if (backgroundLayer != null)
                {
                    backgroundLayer.SetBackground(Theme.Current.Background);
                }
            });

            loadingLayer.WorkQueue.Enqueue(startEventWorkSet, "Initializing UI", () =>
            {
                CreateEventLayer(eventManager);
            });

            loadingLayer.WorkQueue.Enqueue(startEventWorkSet, "Initializing Video Inputs", () =>
            {
                try
                {
                    eventLayer?.LoadVideo();
                }
                catch (Exception ex)
                {
                    Logger.VideoLog.LogException(this, ex);
                    Popuper.PopupMessage("Error loading Video: " + ex.Message);
                }
            });

            loadingLayer.WorkQueue.Enqueue(startEventWorkSet, "Cleaning up old video files", () =>
            {
                try
                {
                    eventLayer?.VideoCheckFileCount();
                }
                catch (Exception ex)
                {
                    Logger.VideoLog.LogException(this, ex);
                    Popuper.PopupMessage("Error Cleaning old videos: " + ex.Message);
                }
            });

            loadingLayer.WorkQueue.Enqueue(startEventWorkSet, "Setting Scene", () =>
            {
                if (eventLayer != null)
                {
                    eventLayer.FinalSetup();

                    while (eventLayer.Root.Alpha < 1)
                    {
                        Thread.Sleep(10);
                        eventLayer.Root.Alpha += 0.05f;
                    }

                    eventLayer.Root.Alpha = 1;
                    eventLayer.StartWebServer();
                }
            });
        }

        protected virtual void CreateEventLayer(EventManager eventManager)
        {
            eventLayer = new EventLayer(this, GraphicsDevice, eventManager, PlatformTools);

            eventLayer.Root.Alpha = 0;
            LayerStack.AddAbove<BackgroundLayer>(eventLayer);

            TestLayer testLayer = LayerStack.GetLayer<TestLayer>();
            if (testLayer != null)
            {
                testLayer.EventLayer = eventLayer;
            }
        }

        protected virtual void OnStartEvent(EventManager eventManager, Event selected)
        {

        }

        public void ErrorLoadingEvent(WorkItem arg1, Exception arg2)
        {
            if (eventLayer != null)
            {
                eventLayer.Dispose();
                eventLayer = null;
            }

            Logger.UI.LogException(this, arg2);

            Popuper.PopupMessage("Error loading event. Please check log files.", () =>
            {
                if (LayerStack.Game is UI.BaseGame)
                {
                    ((UI.BaseGame)LayerStack.Game).Restart(null);
                }
            });
        }

        protected override void Update(GameTime gameTime)
        {
            base.Update(gameTime);

            if (LayerStack != null && LayerStack.InputEventFactory != null)
            {
                TimeSpan sinceMouseMove = DateTime.Now - LayerStack.InputEventFactory.LastMouseUpdateTime;
                IsMouseVisible = sinceMouseMove.TotalSeconds < 5;
            }
        }

        public void ShowNewWindow(Node node)
        {
            PlatformTools.ShowNewWindow(node);
        }

        public void QuickLaunchWindow<T>(EventManager eventManager, KeyboardShortcuts keyMapper)
        {
            if (typeof(T) == typeof(LapRecordsSummaryNode))
            {
                var n = new LapRecordsSummaryNode(eventManager);
                ShowNewWindow(n);
            }

            if (typeof(T) == typeof(PointsSummaryNode))
            {
                var n = new PointsSummaryNode(eventManager);
                n.Refresh();
                ShowNewWindow(n);
            }

            if (typeof(T) == typeof(LapCountSummaryNode))
            {
                var n = new LapCountSummaryNode(eventManager);
                n.Refresh();
                ShowNewWindow(n);
            }

            if (typeof(T) == typeof(PilotChanelList))
            {
                var n = new PilotChanelList(eventManager);
                ShowNewWindow(n);
            }

            if (typeof(T) == typeof(RoundsNode))
            {
                var n = new RoundsNode(eventManager);
                ShowNewWindow(n);
            }

            if (typeof(T) == typeof(ReplayNode))
            {
                var n = new ReplayNode(eventManager, keyMapper);
                n.ReplayRace(eventManager.RaceManager.CurrentRace);
                ShowNewWindow(n);
            }

            if (typeof(T) == typeof(LogNode))
            {
                var n = new LogNode(Logger.AllLog);
                ShowNewWindow(n);
            }

            if (typeof(T) == typeof(EventStatusNodeTopBar))
            {
                var n = new EventStatusNodeTopBar(eventManager);
                ShowNewWindow(n);
            }
        }
    }
}
