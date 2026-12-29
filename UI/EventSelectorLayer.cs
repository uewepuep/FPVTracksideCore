using Composition;
using Composition.Layers;
using Composition.Nodes;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using RaceLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Tools;
using UI.Nodes;
using Webb;

namespace UI
{
    public class EventSelectorLayer : CompositorLayer, IEventSelector
    {
        public event Action<BaseObjectEditorNode<SimpleEvent>> OnOK;

        public EventSelectorEditor Editor { get; private set; }

        private EventWebServer eventWebServer;


        public EventSelectorLayer(GraphicsDevice device, EventSelectorEditor eventSelectorEditor)
            : base(device)
        {
            Editor = eventSelectorEditor;
            
            Editor.OnOK += Editor_OnOK;
            Editor.GeneralSettingsSaved += () =>
            {
                if (LayerStack.Game is UI.BaseGame)
                {
                    ((UI.BaseGame)LayerStack.Game).Restart();
                }
            };

            Root.AddChild(Editor);
        }

        public override void SetLayerStack(LayerStack layerStack)
        {
            base.SetLayerStack(layerStack);

            //Move stuff around for streamer mode.
            BackgroundLayer backgroundLayer = LayerStack.GetLayer<BackgroundLayer>();
            if (backgroundLayer != null)
            {
                backgroundLayer.Uncrop();
            }
        }

        // Lets the REST API list, create and open events from this screen. It
        // stops with the layer, freeing the port for the event's own web server.
        public void StartWebServer(PlatformTools platformTools)
        {
            // This screen has to work whatever is wrong with the web server.
            try
            {
                eventWebServer = new EventWebServer(ApplicationProfileSettings.Instance.EventStorageDirectory.FullName, a => platformTools.Invoke(a), this);
                eventWebServer.Start();
            }
            catch (Exception e)
            {
                Logger.HTTP.LogException(this, e);
            }
        }

        public Profile Profile => Editor.Profile;

        public void EventCreated(SimpleEvent ev)
        {
            Editor.AddCreatedEvent(ev);
        }

        public void OpenEvent(Guid eventId)
        {
            // The API calls this a moment after answering; the screen may have gone by then.
            if (eventWebServer != null)
                Editor.Open(eventId);
        }

        public override void Dispose()
        {
            eventWebServer?.Dispose();
            eventWebServer = null;

            base.Dispose();
        }

        private void Editor_OnOK(BaseObjectEditorNode<SimpleEvent> obj)
        {
            LayerStack?.Remove(this);
            Dispose();

            OnOK?.Invoke(obj);
        }
    }
}
