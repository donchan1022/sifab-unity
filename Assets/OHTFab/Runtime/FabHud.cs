using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace OHTFab
{
    public sealed class FabHud
    {
        private const float InspectorWidth = 360f;
        private const float InspectorInset = 12f;
        private const string Active = "oht-action--active";
        private static readonly string[] MetricNames =
        {
            "EQUIPMENT", "DIRECTED RAILS", "OHT FLEET", "BAYS", "IN MOTION", "BLOCKED",
            "OHT FAULTS", "MAINTENANCE", "DELIVERED", "REPLAY EVENTS"
        };

        private readonly UIDocument document;
        private readonly PanelSettings panel;
        private readonly VisualElement header, footer, inspector, navigator, timelineFill, mapReadout;
        private readonly Label viewMode, fleetSummary, movingSummary, alertSummary, assetHeading;
        private readonly ScrollView scroll;
        private readonly Label[] metrics = new Label[MetricNames.Length];
        private readonly Label detail, events, note, position, clock, source, backendBadge, backendMetrics;
        private readonly Label sourceTitle, eventMetricName;
        private readonly Button play, mode, faultFocus, ohtOnly, speed1, speed10, speed30, liveButton, demoFault;
        private readonly Slider timeline;
        private readonly DonutChart chart;
        private float inspectorWidth = InspectorWidth;
        private float openAmount;
        private bool inspectorRequested;
        private bool liveRequested;
        private bool demoPresentation;
        private bool demoShowHud, demoShowDetails;
        private float demoOpacity=1f, demoFadeSeconds=.5f;

        internal sealed class PresentationState
        {
            internal bool enabled, requested;
            internal float open;
            internal Vector2 scroll;
            internal StyleFloat opacity;
        }

        internal PresentationState CapturePresentation() => new PresentationState
        {
            enabled=document.rootVisualElement.enabledSelf,requested=inspectorRequested,
            open=openAmount,scroll=scroll.scrollOffset,opacity=document.rootVisualElement.style.opacity
        };

        internal void SetDemoPresentation(bool showHud,bool showDetails,float fadeSeconds)
        {
            demoPresentation=true;
            demoShowHud=showHud;
            demoShowDetails=showDetails;
            demoFadeSeconds=Mathf.Max(.01f,fadeSeconds);
            document.rootVisualElement.SetEnabled(false);
        }

        internal void RestorePresentation(PresentationState state)
        {
            demoPresentation=false;
            document.rootVisualElement.SetEnabled(state.enabled);
            document.rootVisualElement.style.opacity=state.opacity;
            header.style.opacity=footer.style.opacity=1f;
            inspectorRequested=state.requested;
            openAmount=state.open;
            inspector.style.display=openAmount>0f?DisplayStyle.Flex:DisplayStyle.None;
            scroll.scrollOffset=state.scroll;
            PlaceInspector();
            mapReadout.style.opacity=1f-Mathf.SmoothStep(0f,1f,openAmount);
        }

        public FabHud(Action toggleMode, Action overview, Action playPause, Action<float> seek,
                      Action<float> speed, Action<string> search, Action faultJump,
                      Action toggleFaultFocus, Action toggleOhtOnly, Action prevOnlyTarget, Action nextOnlyTarget,
                      Action toggleLive)
        {
            panel = ScriptableObject.CreateInstance<PanelSettings>();
            panel.themeStyleSheet = Resources.Load<ThemeStyleSheet>("OHTFab/HudTheme");
            panel.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            panel.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            panel.match = 1f;
            panel.referenceResolution = new Vector2Int(1280, 720);

            var hudObject = new GameObject("FAB HUD");
            hudObject.SetActive(false);
            document = hudObject.AddComponent<UIDocument>();
            document.panelSettings = panel;
            hudObject.SetActive(true);

            var root = document.rootVisualElement;
            root.pickingMode = PickingMode.Ignore;
            root.AddToClassList("oht-hud");
            var stylesheet = Resources.Load<StyleSheet>("OHTFab/HudStyles");
            if (stylesheet != null) root.styleSheets.Add(stylesheet);
            var font = Resources.Load<Font>("OHTFab/Fonts/OhtUiFont") ??
                       Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (font != null) root.style.unityFontDefinition = FontDefinition.FromFont(font);

            header = Add(root, "oht-header");
            var identity = Add(header, "oht-identity");
            identity.Add(Text("OHT DIGITAL TWIN", "oht-kicker"));
            identity.Add(Text("FAB CONTROL", "oht-brand"));
            var actions = Add(header, "oht-actions");
            ActionButton(actions, "OVERVIEW", overview);
            mode = ActionButton(actions, "HOLOGRAM", toggleMode, "oht-mode");
            demoFault = ActionButton(actions, "DEMO FAULT", faultJump);
            faultFocus = ActionButton(actions, "FAULT FOCUS", toggleFaultFocus, "oht-fault-mode");
            ohtOnly = ActionButton(actions, "OHT ONLY", toggleOhtOnly, "oht-mode");
            liveButton = ActionButton(actions, "LIVE SIM", toggleLive, "oht-mode");
            liveButton.tooltip = "Connect to the running simulator";

            var viewport = Add(root, "oht-viewport");
            viewport.pickingMode = PickingMode.Ignore;
            mapReadout = Add(viewport, "oht-map-readout");
            mapReadout.pickingMode = PickingMode.Ignore;
            viewMode = Readout(mapReadout, "FAB VIEW", "CLEANROOM");
            fleetSummary = Readout(mapReadout, "OHT FLEET", "—");
            movingSummary = Readout(mapReadout, "IN MOTION", "—");
            alertSummary = Readout(mapReadout, "ACTIVE ALERTS", "—");
            inspector = Add(viewport, "oht-inspector");
            inspector.style.display = DisplayStyle.None;
            PlaceInspector();

            var inspectorHeader = Add(inspector, "oht-inspector-header");
            inspectorHeader.Add(Text("ASSET INSPECTOR", "oht-inspector-title"));
            assetHeading = Text("", "oht-inspector-id");
            assetHeading.style.display = DisplayStyle.None;
            inspectorHeader.Add(assetHeading);
            navigator = Add(inspectorHeader, "oht-navigator");
            navigator.style.display = DisplayStyle.None;
            ActionButton(navigator, "PREV", prevOnlyTarget);
            position = Text("", "oht-mode-position");
            navigator.Add(position);
            ActionButton(navigator, "NEXT", nextOnlyTarget);

            scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.AddToClassList("oht-scroll");
            scroll.contentContainer.AddToClassList("oht-scroll-content");
            inspector.Add(scroll);
            chart = new DonutChart(scroll);

            var detailCard = Card(scroll, "SELECTED ASSET");
            detail = Text("", "oht-detail");
            note = Text("", "oht-note");
            note.AddToClassList("oht-detail-note");
            detailCard.Add(detail);
            detailCard.Add(note);

            var kpi = Card(scroll, "FAB OVERVIEW");
            for (int i = 0; i < MetricNames.Length; i += 2)
            {
                var row = Add(kpi, "oht-metric-row");
                for (int j = i; j < i + 2; j++)
                {
                    var cell = Add(row, "oht-metric");
                    var metricName = Text(MetricNames[j], "oht-kicker");
                    if (j == MetricNames.Length - 1) eventMetricName = metricName;
                    cell.Add(metricName);
                    metrics[j] = Text("—", "oht-metric-value");
                    cell.Add(metrics[j]);
                }
            }

            var searchRow = Add(Card(scroll, "QUICK SEARCH"), "oht-search-row");
            var finder = new TextField { tooltip = "Enter an equipment or OHT ID" };
            finder.AddToClassList("oht-search");
            finder.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode != KeyCode.Return && evt.keyCode != KeyCode.KeypadEnter) return;
                search((finder.value ?? "").Trim());
                evt.StopPropagation();
            }, TrickleDown.TrickleDown);
            searchRow.Add(finder);
            ActionButton(searchRow, "FOCUS ID", () => search((finder.value ?? "").Trim()));

            events = Text("No events at this time", "oht-detail");
            Card(scroll, "EVENT HISTORY").Add(events);
            backendMetrics = Text("API snapshot disabled.", "oht-note");
            Card(scroll, "TEAM API SNAPSHOT").Add(backendMetrics);

            footer = Add(root, "oht-footer");
            var footerTop = Add(footer, "oht-footer-top");
            var sourceChip = Add(footerTop, "oht-source-chip");
            Add(sourceChip, "oht-source-indicator");
            sourceTitle = Text("RECORDED SIMULATOR", "oht-kicker");
            sourceChip.Add(sourceTitle);
            backendBadge = Text("TEAM API  /  NOT CHECKED", "oht-api-badge");
            footerTop.Add(backendBadge);

            var playback = Add(footer, "oht-playback");
            var transport = Add(playback, "oht-transport");
            play = ActionButton(transport, "PLAY", playPause, "oht-play");
            speed1 = ActionButton(transport, "1×", () => speed(1f));
            speed10 = ActionButton(transport, "10×", () => speed(10f));
            speed30 = ActionButton(transport, "30×", () => speed(30f));
            var seekGroup = Add(playback, "oht-seek");
            timeline = new Slider(0, 1800) { tooltip = "Seek recorded replay" };
            timeline.AddToClassList("oht-timeline");
            timeline.RegisterValueChangedCallback(evt => seek(evt.newValue));
            seekGroup.Add(timeline);
            timelineFill = new VisualElement { pickingMode = PickingMode.Ignore };
            timelineFill.AddToClassList("oht-timeline-fill");
            timeline.Q(className: "unity-base-slider__tracker")?.Add(timelineFill);
            clock = Text("00:00 / 30:00", "oht-clock");
            seekGroup.Add(clock);
            source = Text("", "oht-run");
            footer.Add(source);

            root.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                float width = evt.newRect.width;
                root.EnableInClassList("oht-compact", width < 975f);
                root.EnableInClassList("oht-narrow", width < 510f);
                inspectorWidth = Mathf.Clamp(width - 2f * InspectorInset, 1f, InspectorWidth);
                inspector.style.width = inspectorWidth;
                PlaceInspector();
            });
        }

        private static Label Readout(VisualElement parent, string title, string value)
        {
            var cell = Add(parent, "oht-readout-cell");
            cell.pickingMode = PickingMode.Ignore;
            cell.Add(Text(title, "oht-readout-label"));
            var label = Text(value, "oht-readout-value");
            cell.Add(label);
            return label;
        }

        private static VisualElement Add(VisualElement parent, string className)
        {
            var element = new VisualElement();
            element.AddToClassList(className);
            parent.Add(element);
            return element;
        }

        private static Label Text(string value, string className)
        {
            var label = new Label(value) { enableRichText = false, pickingMode = PickingMode.Ignore };
            label.AddToClassList("oht-text");
            label.AddToClassList(className);
            return label;
        }

        private static VisualElement Card(VisualElement parent, string title)
        {
            var card = Add(parent, "oht-card");
            card.Add(Text(title, "oht-section-title"));
            return card;
        }

        private static Button ActionButton(VisualElement parent, string value, Action action, string extraClass = null)
        {
            var button = new Button(action) { text = value };
            button.AddToClassList("oht-action");
            if (extraClass != null) button.AddToClassList(extraClass);
            parent.Add(button);
            return button;
        }

        public bool ContainsScreenPoint(Vector2 screenPosition)
        {
            var uiPanel = document.rootVisualElement.panel;
            if (uiPanel == null) return false;

            screenPosition.y = Screen.height - screenPosition.y;
            Vector2 point = RuntimePanelUtils.ScreenToPanel(uiPanel, screenPosition);
            return header.worldBound.Contains(point) || footer.worldBound.Contains(point) ||
                   (openAmount > 0f && inspector.worldBound.Contains(point));
        }

        public void SetSelectionPanelVisible(bool visible)
        {
            if(demoPresentation)visible=demoShowDetails && visible;
            if (inspectorRequested == visible) return;
            inspectorRequested = visible;
            if (!visible)
            {
                if (openAmount == 0f) inspector.style.display = DisplayStyle.None;
                return;
            }

            inspector.style.display = DisplayStyle.Flex;
            scroll.scrollOffset = Vector2.zero;
            chart.Restart();
        }

        public void Tick(float dt)
        {
            if(demoPresentation)
            {
                demoOpacity=Mathf.MoveTowards(demoOpacity,demoShowHud?1f:0f,dt/demoFadeSeconds);
                // Keep the inspector independent of the clean-footage HUD switch.
                header.style.opacity=footer.style.opacity=Mathf.SmoothStep(0f,1f,demoOpacity);
            }
            float target = inspectorRequested ? 1f : 0f;
            if (openAmount != target)
            {
                openAmount = Mathf.Lerp(openAmount, target, 1f - Mathf.Exp(-13f * dt));
                if (Mathf.Abs(openAmount - target) < .001f) openAmount = target;
                PlaceInspector();
                mapReadout.style.opacity = (demoPresentation?Mathf.SmoothStep(0f,1f,demoOpacity):1f) *
                    (1f - Mathf.SmoothStep(0f, 1f, openAmount));
                if (openAmount == 0f) inspector.style.display = DisplayStyle.None;
            }
            if (inspectorRequested) chart.Tick(dt);
            if(demoPresentation)
                mapReadout.style.opacity=Mathf.SmoothStep(0f,1f,demoOpacity)*(1f-Mathf.SmoothStep(0f,1f,openAmount));
        }

        private void PlaceInspector()
        {
            inspector.style.left = Mathf.Lerp(-inspectorWidth, InspectorInset, openAmount);
        }

        public void UpdateSpecialModes(bool fault, bool oht, int index, int count, bool selectedTarget)
        {
            faultFocus.text = fault ? "EXIT FAULT (" + count + ")" : "FAULT FOCUS";
            ohtOnly.text = oht ? "EXIT OHT" : "OHT ONLY";
            navigator.style.display = (fault || oht) && selectedTarget ? DisplayStyle.Flex : DisplayStyle.None;
            position.text = (fault ? "FAULT " : "OHT ") + (index + 1) + " / " + count;
            faultFocus.EnableInClassList("oht-action--fault", fault);
            ohtOnly.EnableInClassList(Active, oht);
        }

        public void SetEmbedded()
        {
            backendBadge.style.display = DisplayStyle.None;
        }

        public void UseExternalModeSelector()
        {
            liveButton.style.display = DisplayStyle.None;
        }

        public void UpdateBackendProbe(string message, bool healthy)
        {
            backendBadge.text = "TEAM API  /  " + message;
            backendBadge.EnableInClassList("oht-api-ok", healthy);
            backendBadge.EnableInClassList("oht-api-warn", !healthy);
        }

        public void UpdateViewMode(bool hologram, bool transitioning)
        {
            viewMode.text = transitioning ? "TRANSITION" : hologram ? "HOLOGRAM" : "CLEANROOM";
            mapReadout.EnableInClassList("oht-map-hologram", hologram);
            viewMode.EnableInClassList("oht-readout-transition", transitioning);
        }

        public void UpdateSelectionHeading(string id)
        {
            assetHeading.text = id ?? "";
            assetHeading.style.display = id == null ? DisplayStyle.None : DisplayStyle.Flex;
        }

        public void UpdateBackendSummary(string value) => backendMetrics.text = value;
        public void UpdateSelected(string value) => detail.text = value;
        public void UpdateSelectionNote(string value) => note.text = value;
        public void UpdateEvents(string value) => events.text = value;

        public void UpdateMetrics(int equipment, int rails, int fleet, int bays, int moving, int blocked,
                                  int faulted, int maintenance, int delivered, long eventCount, int allEvents, bool live, bool teamWindow)
        {
            fleetSummary.text = fleet.ToString("N0");
            movingSummary.text = moving.ToString("N0");
            alertSummary.text = (faulted + maintenance).ToString("N0");
            alertSummary.EnableInClassList("oht-readout-alert", faulted + maintenance > 0);
            metrics[0].text = equipment.ToString("N0");
            metrics[1].text = rails.ToString("N0");
            metrics[2].text = fleet.ToString("N0");
            metrics[3].text = bays.ToString("N0");
            metrics[4].text = moving.ToString("N0");
            metrics[5].text = blocked.ToString("N0");
            metrics[6].text = faulted.ToString("N0");
            metrics[7].text = maintenance.ToString("N0");
            metrics[8].text = teamWindow ? "—" : delivered.ToString("N0");
            eventMetricName.text = teamWindow ? "CONFIRMED SEQ" : live ? "SOURCE EVENTS" : "REPLAY EVENTS";
            metrics[9].text = live ? eventCount.ToString("N0") : eventCount.ToString("N0") + " / " + allEvents.ToString("N0");
        }

        public void UpdateDonut(int[] values) => chart.SetFleet(values);
        public void UpdateAreaShare(int inArea, int all, string area) => chart.SetArea(inArea, all, area);

        public void UpdateSourceMode(string liveStatus, bool unavailable, double? displayDelaySeconds,
                                     float? bufferSeconds, double? lastDataAgeSeconds)
        {
            liveRequested = liveStatus != null;
            string sourceText = liveStatus ?? "RECORDED SIMULATOR";
            if (displayDelaySeconds.HasValue && bufferSeconds.HasValue)
                sourceText += $"  /  DISPLAY DELAY {displayDelaySeconds.Value:0.0}s  /  BUFFER {bufferSeconds.Value:0.0}s";
            else if (lastDataAgeSeconds.HasValue)
                sourceText += $"  /  LAST DATA {lastDataAgeSeconds.Value:0.0}s AGO";
            sourceTitle.text = sourceText;
            sourceTitle.style.color = unavailable ? new StyleColor(new Color32(255, 208, 150, 255)) :
                new StyleColor(StyleKeyword.Null);
            liveButton.text = liveRequested ? "REPLAY" : "LIVE SIM";
            liveButton.EnableInClassList(Active, liveRequested);
            liveButton.tooltip = liveRequested ? "Return to recorded replay" : "Connect to the running simulator";
            play.SetEnabled(!liveRequested);
            speed1.SetEnabled(!liveRequested);
            speed10.SetEnabled(!liveRequested);
            speed30.SetEnabled(!liveRequested);
            timeline.SetEnabled(!liveRequested);
            demoFault.SetEnabled(!liveRequested);
        }

        public void UpdateTimeline(float seconds, float end, bool playing, bool hologram, float speed, string runId)
        {
            timeline.highValue = end;
            timeline.SetValueWithoutNotify(seconds);
            timelineFill.style.width = Length.Percent(end > 0f ? 100f * Mathf.Clamp01(seconds / end) : 0f);
            play.text = playing ? "PAUSE" : "PLAY";
            play.EnableInClassList(Active, playing);
            mode.text = hologram ? "CLEANROOM" : "HOLOGRAM";
            mode.EnableInClassList(Active, hologram);
            speed1.EnableInClassList(Active, !liveRequested && speed == 1f);
            speed10.EnableInClassList(Active, !liveRequested && speed == 10f);
            speed30.EnableInClassList(Active, !liveRequested && speed == 30f);
            clock.text = Clock(seconds) + " / " + Clock(end);
            source.text = "RUN  " + runId;
        }

        private static string Clock(float time)
        {
            int seconds = Mathf.FloorToInt(Mathf.Max(0f, time));
            int days = seconds / 86400;
            if (days > 0) return $"D{days} {seconds / 3600 % 24:00}:{seconds / 60 % 60:00}:{seconds % 60:00}";
            return (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
        }

        public void Dispose()
        {
            if (document != null) UnityEngine.Object.Destroy(document.gameObject);
            if (panel != null) UnityEngine.Object.Destroy(panel);
        }

        private sealed class DonutChart
        {
            private const float Duration = .65f;
            private const int StateCount = 7;
            private static readonly string[] StateNames =
            {
                "Moving", "Blocked", "Fault", "Loading", "Unloading", "Idle", "Unknown"
            };
            private static readonly Color[] StateColors =
            {
                new Color32(66, 211, 250, 255), new Color32(255, 181, 69, 255),
                new Color32(255, 103, 117, 255), new Color32(249, 221, 108, 255),
                new Color32(251, 139, 86, 255), new Color32(106, 144, 170, 255),
                new Color32(175, 141, 220, 255)
            };
            private static readonly Color TrackColor = new Color32(32, 57, 76, 255);
            private static readonly Color AreaRemainder = new Color32(81, 109, 133, 255);

            private readonly VisualElement ring;
            private readonly Label title, centerValue, centerCaption;
            private readonly VisualElement[] rows = new VisualElement[StateCount], swatches = new VisualElement[StateCount];
            private readonly Label[] names = new Label[StateCount], numbers = new Label[StateCount];
            private readonly float[] from = new float[StateCount], current = new float[StateCount];
            private readonly int[] target = new int[StateCount];
            private string area;
            private int count = StateCount;
            private float sweepTime, valueTime;

            public DonutChart(VisualElement parent)
            {
                var card = Card(parent, "OHT FLEET STATUS");
                title = card.Q<Label>();
                var row = Add(card, "oht-chart-row");
                ring = Add(row, "oht-donut");
                ring.generateVisualContent += Draw;
                var center = Add(ring, "oht-donut-center");
                centerValue = Text("0", "oht-donut-value");
                centerCaption = Text("OHT", "oht-kicker");
                center.Add(centerValue);
                center.Add(centerCaption);

                var legend = Add(row, "oht-legend");
                for (int i = 0; i < StateCount; i++)
                {
                    rows[i] = Add(legend, "oht-legend-row");
                    swatches[i] = Add(rows[i], "oht-swatch");
                    swatches[i].style.backgroundColor = StateColors[i];
                    names[i] = Text(StateNames[i], "oht-state");
                    numbers[i] = Text("0", "oht-state-count");
                    rows[i].Add(names[i]);
                    rows[i].Add(numbers[i]);
                }
            }

            public void SetFleet(int[] values)
            {
                bool switched = area != null;
                area = null;
                if (switched) Configure("OHT FLEET STATUS", "OHT", StateCount);

                bool changed = false;
                for (int i = 0; i < StateCount; i++)
                {
                    int value = Mathf.Max(0, values[i]);
                    changed |= target[i] != value;
                    target[i] = value;
                }
                if (switched) Restart();
                else if (changed) Retarget();
            }

            public void SetArea(int inArea, int all, string areaName)
            {
                areaName = string.IsNullOrEmpty(areaName) ? "Unknown area" : areaName;
                bool switched = area != areaName;
                area = areaName;
                all = Mathf.Max(0, all);
                inArea = Mathf.Clamp(inArea, 0, all);
                bool changed = target[0] != inArea || target[1] != all - inArea;
                target[0] = inArea;
                target[1] = all - inArea;
                if (switched)
                {
                    Configure("PROCESS AREA SHARE", "OF FAB", 2);
                    names[0].text = area;
                    names[1].text = "Other areas";
                    swatches[1].style.backgroundColor = AreaRemainder;
                    Restart();
                }
                else if (changed) Retarget();
            }

            private void Configure(string heading, string units, int legendCount)
            {
                title.text = heading;
                centerCaption.text = units;
                count = legendCount;
                for (int i = 0; i < StateCount; i++)
                {
                    rows[i].style.display = i < count ? DisplayStyle.Flex : DisplayStyle.None;
                    names[i].text = StateNames[i];
                    swatches[i].style.backgroundColor = StateColors[i];
                }
            }

            public void Restart()
            {
                Array.Clear(current, 0, StateCount);
                sweepTime = 0f;
                Retarget();
                Refresh();
            }

            private void Retarget()
            {
                Array.Copy(current, from, StateCount);
                valueTime = 0f;
            }

            public void Tick(float dt)
            {
                if (sweepTime >= Duration && valueTime >= Duration) return;
                sweepTime = Mathf.Min(Duration, sweepTime + dt);
                valueTime = Mathf.Min(Duration, valueTime + dt);
                float progress = EaseOut(valueTime / Duration);
                for (int i = 0; i < count; i++) current[i] = Mathf.Lerp(from[i], target[i], progress);
                Refresh();
            }

            private static float EaseOut(float t)
            {
                float remaining = 1f - t;
                return 1f - remaining * remaining * remaining;
            }

            private void Refresh()
            {
                float total = 0f;
                for (int i = 0; i < count; i++)
                {
                    total += current[i];
                    numbers[i].text = Mathf.RoundToInt(current[i]).ToString("N0");
                }
                int areaTotal = target[0] + target[1];
                centerValue.text = area == null ? Mathf.RoundToInt(total).ToString("N0") :
                    (areaTotal > 0 ? (100f * current[0] / areaTotal).ToString("0.0") + "%" : "—");
                ring.MarkDirtyRepaint();
            }

            private void Draw(MeshGenerationContext context)
            {
                Vector2 center = ring.contentRect.center;
                float radius = Mathf.Min(ring.contentRect.width, ring.contentRect.height) * .5f - 8f;
                if (radius <= 0f) return;

                var painter = context.painter2D;
                painter.lineWidth = 10f;
                painter.lineCap = LineCap.Butt;
                StrokeArc(painter, center, radius, TrackColor, -90f, 270f);
                float total = 0f;
                for (int i = 0; i < count; i++) total += current[i];
                if (total <= 0f || sweepTime <= 0f) return;

                float cursor = -90f;
                float limit = cursor + 360f * EaseOut(sweepTime / Duration);
                for (int i = 0; i < count && cursor < limit; i++)
                {
                    float end = cursor + 360f * current[i] / total;
                    float visibleEnd = Mathf.Min(end, limit);
                    Color color = area != null && i == 1 ? AreaRemainder : StateColors[i];
                    if (visibleEnd > cursor + .001f)
                        StrokeArc(painter, center, radius, color, cursor, visibleEnd);
                    cursor = end;
                }
            }

            private static void StrokeArc(Painter2D painter, Vector2 center, float radius,
                                          Color color, float start, float end)
            {
                painter.strokeColor = color;
                painter.BeginPath();
                if (end - start > 180f)
                {
                    painter.Arc(center, radius, start, start + 180f, ArcDirection.Clockwise);
                    start += 180f;
                }
                painter.Arc(center, radius, start, end, ArcDirection.Clockwise);
                painter.Stroke();
            }
        }
    }
}
