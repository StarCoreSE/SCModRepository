using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Sandbox.ModAPI;
using StarCore.ShareTrack.API;
using StarCore.ShareTrack.API.CoreSystem;
using StarCore.ShareTrack.HeartNetworking;
using StarCore.ShareTrack.HeartNetworking.Custom;
using StarCore.ShareTrack.ShipTracking;
using VRage;
using VRage.Game.ModAPI;
using VRage.Input;
using VRageMath;
using BlendTypeEnum = VRageRender.MyBillboard.BlendTypeEnum;

namespace StarCore.ShareTrack
{
    /// <summary>
    /// Shift-M menu
    /// </summary>
    public class AllGridsList
    {

        public static AllGridsList I;

        public static Dictionary<string, int> PointValues = new Dictionary<string, int>();
        public static string[][] CrossedClimbingCostGroups = Array.Empty<string[]>();


        private static readonly Dictionary<long, IMyPlayer> AllPlayers = new Dictionary<long, IMyPlayer>();

        public static HudAPIv2.HUDMessage
            IntegretyMessage;

        public static ShipTracker.NametagSettings NametagViewState = ShipTracker.NametagSettings.PlayerName;

        private readonly Dictionary<MyKeys, Action> _keyAndActionPairs = new Dictionary<MyKeys, Action>
        {
            [MyKeys.M] = () =>
            {
                if (!MasterSession.Config.AllowGridTracking)
                    return;

                var castGrid = RaycastGridFromCamera();
                if (castGrid == null)
                    return;

                if (!TrackingManager.I.IsGridTracked(castGrid))
                    TrackingManager.I.TrackGrid(castGrid);
                else
                    TrackingManager.I.UntrackGrid(castGrid);
            },
            [MyKeys.N] = () =>
            {
                IntegretyMessage.Visible = !IntegretyMessage.Visible;
                MyAPIGateway.Utilities.ShowNotification("ShipTracker: Hud visibility set to " +
                                                        IntegretyMessage.Visible);
            },
            [MyKeys.J] = () =>
            {
                NametagViewState++;
                if (NametagViewState > (ShipTracker.NametagSettings)3)
                    NametagViewState = 0;
                MyAPIGateway.Utilities.ShowNotification(
                    "ShipTracker: Nameplate visibility set to " + NametagViewState);
            },
            [MyKeys.T] = () =>
            {
                I?._hudPointsList?.CycleViewState();
            },
        };

        private StringBuilder _displayStringBuilder = new StringBuilder();
        private readonly List<IMyPlayer> _listPlayers = new List<IMyPlayer>();
        private readonly Dictionary<string, FactionStats> _facStats = new Dictionary<string, FactionStats>();

        // Get the sphere model based on the given cap color

        private bool _awaitingTrackRequest = true;
        private Func<string, MyTuple<string, float>> _climbingCostFunction;

        public string[] WeaponSubtytes = Array.Empty<string>();

        private void ParsePointsDict(object message)
        {
            try
            {
                var dict = message as Dictionary<string, int>;
                if (dict != null)
                {
                    PointValues = dict;
                    return;
                }

                var climbCostFunc = message as Func<string, MyTuple<string, float>>;
                if (climbCostFunc != null)
                {
                    _climbingCostFunction = climbCostFunc;
                    return;
                }

                var crossedGroups = message as string[][];
                if (crossedGroups != null)
                {
                    CrossedClimbingCostGroups = crossedGroups;
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
        }

        private void HudRegistered()
        {
            // Avoid bootlock when opening world with autotracked grids.
            TrackingManager.Init();

            _hudPointsList = new HudPointsList();

            IntegretyMessage = new HudAPIv2.HUDMessage(scale: 1.15f, font: "BI_SEOutlined",
                Message: new StringBuilder(""), origin: new Vector2D(.51, .95), hideHud: false,
                blend: BlendTypeEnum.PostPP)
            {
                Visible = true
            };
        }

        private void HandleKeyInputs()
        {
            if (!MyAPIGateway.Input.IsAnyShiftKeyPressed())
                return;

            foreach (var pair in _keyAndActionPairs)
                if (MyAPIGateway.Input.IsNewKeyPressed(pair.Key))
                    pair.Value.Invoke();
        }

        private void UpdateTrackingData()
        {
            if (MasterSession.I.Ticks % 59 != 0)
                return;

            lock (TrackingManager.I.TrackedGrids)
            {
                foreach (var shipTracker in TrackingManager.I.TrackedGrids.Values)
                {
                    shipTracker.Update();
                }
            }

            if (IntegretyMessage == null || !MasterSession.I.TextHudApi.Heartbeat)
                return;

            var tt = new StringBuilder(IntegretyMessage.Message.Length);

            // Clear the dictionaries to remove old data
            _facStats.Clear();

            MainTrackerUpdate(_facStats);

            TeamBpCalc(tt, _facStats);

            if (!IntegretyMessage.Message.Equals(tt))
            {
                IntegretyMessage.Message = tt;
            }
            
            IntegretyMessage.Origin = new Vector2D(0.975 - IntegretyMessage.GetTextLength().X, IntegretyMessage.Origin.Y);
        }


        private void MainTrackerUpdate(Dictionary<string, FactionStats> facStats)
        {
            foreach (var shipTracker in TrackingManager.I.TrackedGrids.Values)
            {
                if (!shipTracker.IsFactionVisible())
                    continue;

                var factionName = shipTracker.FactionTag.Length > 6 ? shipTracker.FactionTag.Substring(0, 6) : shipTracker.FactionTag;
                var ownerName = shipTracker.OwnerName;

                if (!shipTracker.IsFunctional)
                    continue;

                FactionStats stats;
                if (!facStats.TryGetValue(factionName, out stats))
                {
                    stats = new FactionStats();
                    facStats.Add(factionName, stats);
                }

                stats.Mass += shipTracker.Mass;
                stats.Battlepoints += shipTracker.BattlePoints;
                stats.MiscBp += shipTracker.RemainingPoints;
                stats.PowerBp += shipTracker.PowerPoints;
                stats.OffensiveBp += shipTracker.OffensivePoints;
                stats.MovementBp += shipTracker.MovementPoints;

                var weaponCount = 0;
                foreach (var kvp in shipTracker.WeaponCounts)
                {
                    weaponCount += kvp.Value;
                }

                var powerString = FormatPower(Math.Round(shipTracker.TotalPower, 1));
                var thrustString = FormatThrust(Math.Round(shipTracker.TotalThrust, 2));

                stats.ShipDisplayStrings.Add(CreateGridDisplayString(ownerName, shipTracker, weaponCount, powerString, thrustString));
            }
        }

        private string FormatPower(double currentPower)
        {
            return currentPower > 1000 ? $"{Math.Round(currentPower / 1000, 1)}GW" : $"{currentPower}MW";
        }

        private string FormatThrust(double installedThrust)
        {
            var thrustInMega = Math.Round(installedThrust / 1e6, 1);
            return thrustInMega > 1e2 ? $"{Math.Round(thrustInMega / 1e3, 2)}GN" : $"{thrustInMega}MN";
        }

        private string CreateGridDisplayString(string ownerName, ShipTracker tracker, int wep, string power, string thrust)
        {
            var ownerDisplay = ownerName != null
                ? ownerName.Substring(0, Math.Min(ownerName.Length, 7))
                : tracker.GridName;
            var integrityPercent =
                (int)(tracker.GridIntegrity / tracker.OriginalGridIntegrity *
                      100); // TODO fix this to use hull integrity

            var weaponColor = wep == 0 ? "red" : "Orange";

            var functionalColor = tracker.IsFunctional ? "white" : "red";
            var integrityColor = integrityPercent >= 75 ? "White" : integrityPercent >= 50 ? "LightCoral" : integrityPercent >= 25 ? "IndianRed" : "FireBrick";

            var siegeColor = "white";
            string siegeDisplay = "";
            if (tracker.FieldGenerator != null)
            {
                siegeDisplay = tracker.IsSiegeActive ? "[SIEGED] " : "";
                siegeColor = tracker.IsSiegeActive ? tracker.GeneratorDisplayBlink == 1 ? "red" : "yellow" : "white";

                tracker.GeneratorDisplayBlink = 1 - tracker.GeneratorDisplayBlink;
            }

            _displayStringBuilder
                .AppendFormat("<color={0}>{1}<color={2}>{3,-8}<color={4}>{5,3}%<color={6}> ", siegeColor, siegeDisplay, functionalColor, ownerDisplay, integrityColor, integrityPercent, functionalColor)
                .AppendFormat("P:<color=orange>{0,3}<color={1}> ", power, functionalColor)
                .AppendFormat("T:<color=orange>{0,3}<color={1}> ", thrust, functionalColor)
                .AppendFormat("W:<color={0}>{1}<color={2}> ", weaponColor, wep, functionalColor);

            if (ShieldApi.IsReady)
            {
                int shieldPercent = (int)tracker.CurrentShieldPercent;
                string shieldColor = shieldPercent <= 0
                    ? "red"
                    : $"{255},{255 - tracker.CurrentShieldHeat * 2.5f},{255 - tracker.CurrentShieldHeat * 2.5f}";
                _displayStringBuilder.AppendFormat("S:<color={0}>{1,3}%<color=white>", shieldColor, shieldPercent);
            }

            string result = _displayStringBuilder.ToString();
            _displayStringBuilder.Clear();

            return result;
        }


        private static void TeamBpCalc(StringBuilder teamHeader, Dictionary<string, FactionStats> facStats)
        {
            foreach (var factionKvp in facStats)
            {
                string faction = factionKvp.Key;
                FactionStats stats = factionKvp.Value;

                if (stats.ShipDisplayStrings.Count == 0) continue;

                var massMkg = stats.Mass / 1e6;
                var totalBpPctScalar = 100f / stats.Battlepoints;

                teamHeader.Append("<color=orange>---- ")
                    .Append(faction)
                    .Append(" : ")
                    .AppendFormat("{0:0.00}M : {1}bp <color=orange>[", massMkg, stats.Battlepoints);

                teamHeader.AppendFormat("<color=Red>{0}<color=white>%<color=orange>|", (int)(stats.OffensiveBp * totalBpPctScalar + 0.5f))
                    .AppendFormat("<color=Green>{0}<color=white>%<color=orange>|", (int)(stats.PowerBp * totalBpPctScalar + 0.5f))
                    .AppendFormat("<color=DeepSkyBlue>{0}<color=white>%<color=orange>|", (int)(stats.MovementBp * totalBpPctScalar + 0.5f))
                    .AppendFormat("<color=LightGray>{0}<color=white>%<color=orange>]", (int)(stats.MiscBp * totalBpPctScalar + 0.5f))
                    .AppendLine(" ---------");

                foreach (var gridInfo in stats.ShipDisplayStrings)
                {
                    teamHeader.AppendLine(gridInfo);
                }
            }
        }

        public static IMyPlayer GetOwner(long v)
        {
            IMyPlayer owner;
            return AllPlayers.TryGetValue(v, out owner) ? owner : null;
        }

        public static IMyCubeGrid RaycastGridFromCamera()
        {
            var camMat = MyAPIGateway.Session.Camera.WorldMatrix;
            var hits = new List<IHitInfo>();
            MyAPIGateway.Physics.CastRay(camMat.Translation, camMat.Translation + camMat.Forward * 500, hits);
            foreach (var hit in hits)
            {
                var grid = hit.HitEntity as IMyCubeGrid;

                if (grid?.Physics != null)
                    return grid;
            }

            return null;
        }

        #region API Fields

        public WcApi WcApi { get; private set; }
        public ShieldApi ShieldApi { get; private set; }
        public RtsApi RtsApi { get; private set; }
        public FieldGeneratorAPI FieldGeneratorAPI { get; private set; }

        private HudPointsList _hudPointsList;

        #endregion


        #region Public Methods

        public void Init()
        {
            I = this;
            MasterSession.I.HudRegistered += HudRegistered;

            MyAPIGateway.Utilities.ShowMessage("ShareTrack",
                "Aim at a grid and press:" +
                "\n- Shift+T to show grid stats." +
                "\n- Shift+M to track a grid." +
                "\n- Shift+J to cycle nametag style."
                );

            MyAPIGateway.Utilities.RegisterMessageHandler(2546247, ParsePointsDict);

            // Check if the current instance is not a dedicated server
            if (MyAPIGateway.Utilities.IsDedicated)
                TrackingManager.Init();
        }

        /// <summary>
        /// This has to come late in startup, as WeaponCore can receive its weapon definitions late into loading.
        /// </summary>
        public void InitApi()
        {
            WcApi = new WcApi();
            WcApi?.Load(() =>
            {
                List<string> subtypes = new List<string>();

                foreach (var definition in WcApi.WeaponDefinitions)
                    subtypes.AddRange(definition.Assignments.MountPoints.Select(m => m.SubtypeId));

                WeaponSubtytes = subtypes.ToArray();
            }, true);

            // Initialize the SH_api and load it if it's not null
            ShieldApi = new ShieldApi();
            ShieldApi?.Load();

            // Initialize the RTS_api and load it if it's not null
            RtsApi = new RtsApi();
            RtsApi?.Load();

            FieldGeneratorAPI = new FieldGeneratorAPI();
            FieldGeneratorAPI?.LoadAPI();
        }

        public void Close()
        {
            Log.Info("Start PointCheck.UnloadData()");

            WcApi?.Unload();
            ShieldApi?.Unload();
            RtsApi?.Unload();
            FieldGeneratorAPI?.UnloadAPI();
            if (PointValues != null)
            {
                PointValues.Clear();
                AllPlayers.Clear();
            }

            MyAPIGateway.Utilities.UnregisterMessageHandler(2546247, ParsePointsDict);

            I = null;
        }

        public void UpdateAfterSimulation()
        {
            // Send request to server for tracked grids.
            if (_awaitingTrackRequest && !MyAPIGateway.Session.IsServer)
            {
                HeartNetwork.I.SendToServer(new SyncRequestPacket());
                _awaitingTrackRequest = false;
            }

            try
            {
                UpdateTrackingData();
            }
            catch (Exception e)
            {
                Log.Error($"Exception in UpdateAfterSimulation TryCatch 01: {e}");
            }

            try
            {
                if (MasterSession.I.Ticks % 61 == 0)
                {
                    AllPlayers.Clear();
                    MyAPIGateway.Multiplayer.Players.GetPlayers(_listPlayers, delegate(IMyPlayer p)
                        {
                            AllPlayers.Add(p.IdentityId, p);
                            return false;
                        }
                    );
                }
            }
            catch (Exception e)
            {
                Log.Error($"Exception in UpdateAfterSimulation TryCatch 02: {e}");
            }
        }

        public void Draw()
        {
            //if you are the server do nothing here
            if (MyAPIGateway.Utilities.IsDedicated || !MasterSession.I.TextHudApi.Heartbeat)
                return;
            try
            {
                if (MyAPIGateway.Session?.Camera != null && MyAPIGateway.Session.CameraController != null &&
                    !MyAPIGateway.Gui.ChatEntryVisible &&
                    !MyAPIGateway.Gui.IsCursorVisible && MyAPIGateway.Gui.GetCurrentScreen == MyTerminalPageEnum.None)
                    HandleKeyInputs();

                foreach (var tracker in TrackingManager.I.TrackedGrids.Values)
                    tracker.UpdateHud();

                _hudPointsList?.UpdateDraw();
            }
            catch (Exception e)
            {
                Log.Error($"Exception in Draw: {e}");
            }
        }

        public static void ClimbingCostRename(ref string blockDisplayName, ref float climbingCostMultiplier)
        {
            if (I._climbingCostFunction == null)
                return;
            var results = I._climbingCostFunction.Invoke(blockDisplayName);

            blockDisplayName = results.Item1;
            climbingCostMultiplier = results.Item2;
        }

        #endregion

        private class FactionStats
        {
            public List<string> ShipDisplayStrings = new List<string>();
            public double Mass = 0;
            public int Battlepoints = 0;
            public int MiscBp = 0;
            public int PowerBp = 0;
            public int OffensiveBp = 0;
            public int MovementBp = 0;
        }
    }
}