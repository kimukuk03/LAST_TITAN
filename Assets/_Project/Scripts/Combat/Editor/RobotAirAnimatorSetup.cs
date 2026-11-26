using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace CowMeat.Combat.EditorTools
{
    /// <summary>
    /// Adds the Space jump / hover states to the project's robot controller (Assets/_Project/Animation/Robot/RobotMech.controller,
    /// a generated copy: the MediumMechStriker originals are never modified). Clips are copied from the mech FBX like the others.
    ///  Parameters: Grounded (bool, default true), Hover (bool), Jump (trigger).
    ///  States: JumpUp (a8Jump) -> Fall (a8Falling, loop) / Hover (a8JumpJetFlying, loop) -> Land (a8Landing) -> Locomotion.
    ///  Locomotion / Dash / one-shots fall into Fall when the robot leaves the ground, so every air situation is covered.
    /// Idempotent (existing air states are replaced). Applied automatically once when the controller lacks "Grounded",
    /// and by CharacterAssetBuilder when it rebuilds the controller.
    /// </summary>
    [InitializeOnLoad]
    public static class RobotAirAnimatorSetup
    {
        private static readonly string[] AirStates = { "JumpUp", "Fall", "Hover", "Land" };

        static RobotAirAnimatorSetup()
        {
            EditorApplication.delayCall += () =>
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                var ac = AssetDatabase.LoadAssetAtPath<AnimatorController>(CharacterAssetBuilder.RobotControllerPath);
                if (!ac || HasParam(ac, "Grounded")) return;
                AddAirStates(ac);
                AssetDatabase.SaveAssets();
                Debug.Log($"[RobotAirAnimatorSetup] Added jump / fall / hover / land states to {CharacterAssetBuilder.RobotControllerPath}");
            };
        }

        [MenuItem("Tools/Combat/Add Robot Jump + Hover Animator States", priority = 42)]
        public static void Run()
        {
            var ac = AssetDatabase.LoadAssetAtPath<AnimatorController>(CharacterAssetBuilder.RobotControllerPath);
            if (!ac) { Debug.LogError($"[RobotAirAnimatorSetup] {CharacterAssetBuilder.RobotControllerPath} not found"); return; }
            AddAirStates(ac);
            AssetDatabase.SaveAssets();
            Debug.Log("[RobotAirAnimatorSetup] Robot air states updated");
        }

        private static bool HasParam(AnimatorController ac, string name)
        {
            foreach (var p in ac.parameters) if (p.name == name) return true;
            return false;
        }

        private static AnimatorState Find(AnimatorStateMachine sm, string name)
        {
            foreach (var cs in sm.states) if (cs.state.name == name) return cs.state;
            return null;
        }

        private static AnimatorStateTransition Fixed(AnimatorStateTransition t, float duration)
        {
            t.hasFixedDuration = true;
            t.duration = duration;
            return t;
        }

        public static void AddAirStates(AnimatorController ac)
        {
            const string folder = CharacterAssetBuilder.AnimRoot + "/Robot/Clips";
            var jumpClip = CharacterAssetBuilder.CopyClip(CharacterAssetBuilder.MechFbx, "a8Jump", folder, false);
            var fallClip = CharacterAssetBuilder.CopyClip(CharacterAssetBuilder.MechFbx, "a8Falling", folder, true);
            var landClip = CharacterAssetBuilder.CopyClip(CharacterAssetBuilder.MechFbx, "a8Landing", folder, false);
            var jetClip = CharacterAssetBuilder.CopyClip(CharacterAssetBuilder.MechFbx, "a8JumpJetFlying", folder, true);

            if (!HasParam(ac, "Grounded"))
                ac.AddParameter(new AnimatorControllerParameter { name = "Grounded", type = AnimatorControllerParameterType.Bool, defaultBool = true });
            if (!HasParam(ac, "Hover")) ac.AddParameter("Hover", AnimatorControllerParameterType.Bool);
            if (!HasParam(ac, "Jump")) ac.AddParameter("Jump", AnimatorControllerParameterType.Trigger);

            var sm = ac.layers[0].stateMachine;
            // Idempotent: drop previous air states and the Any State transitions into them.
            foreach (var t in sm.anyStateTransitions)
                if (t.destinationState && System.Array.IndexOf(AirStates, t.destinationState.name) >= 0) sm.RemoveAnyStateTransition(t);
            foreach (var n in AirStates)
            {
                var old = Find(sm, n);
                if (old) sm.RemoveState(old);
            }

            var loco = Find(sm, "Locomotion");
            var dash = Find(sm, "Dash");
            if (!loco) { Debug.LogError("[RobotAirAnimatorSetup] Locomotion state missing"); return; }

            var jump = sm.AddState("JumpUp", new Vector3(0, -260));
            jump.motion = jumpClip;
            jump.speed = 1.2f;  // the clip is 1.77 s; a 45 m/s jump is ~1.4 s in the air
            var fall = sm.AddState("Fall", new Vector3(250, -260));
            fall.motion = fallClip;
            var hover = sm.AddState("Hover", new Vector3(250, -340));
            hover.motion = jetClip;
            var land = sm.AddState("Land", new Vector3(500, -260));
            land.motion = landClip;
            land.speed = 1.3f;

            // Jump takeoff from anywhere (not while dead). Offset skips most of the crouch anticipation: the robot
            // already leaves the ground on the press.
            var toJump = Fixed(sm.AddAnyStateTransition(jump), 0.06f);
            toJump.AddCondition(AnimatorConditionMode.If, 0f, "Jump");
            toJump.AddCondition(AnimatorConditionMode.IfNot, 0f, "Dead");
            toJump.canTransitionToSelf = false;
            toJump.offset = 0.15f;

            var jumpToHover = Fixed(jump.AddTransition(hover), 0.15f);
            jumpToHover.AddCondition(AnimatorConditionMode.If, 0f, "Hover");
            var jumpToLand = Fixed(jump.AddTransition(land), 0.08f);
            jumpToLand.AddCondition(AnimatorConditionMode.If, 0f, "Grounded");
            var jumpToFall = Fixed(jump.AddTransition(fall), 0.2f);
            jumpToFall.hasExitTime = true;
            jumpToFall.exitTime = 0.85f;

            var fallToHover = Fixed(fall.AddTransition(hover), 0.15f);
            fallToHover.AddCondition(AnimatorConditionMode.If, 0f, "Hover");
            var fallToLand = Fixed(fall.AddTransition(land), 0.06f);
            fallToLand.AddCondition(AnimatorConditionMode.If, 0f, "Grounded");

            var hoverToLand = Fixed(hover.AddTransition(land), 0.08f);
            hoverToLand.AddCondition(AnimatorConditionMode.If, 0f, "Grounded");
            var hoverToFall = Fixed(hover.AddTransition(fall), 0.25f);
            hoverToFall.AddCondition(AnimatorConditionMode.IfNot, 0f, "Hover");

            // Landing recovery; cut short when the robot walks / runs off right away (no frozen legs while sliding).
            var landToLoco = Fixed(land.AddTransition(loco), 0.2f);
            landToLoco.hasExitTime = true;
            landToLoco.exitTime = 0.7f;
            var landRun = Fixed(land.AddTransition(loco), 0.2f);
            landRun.AddCondition(AnimatorConditionMode.Greater, 12f, "SignedSpeed");
            var landBack = Fixed(land.AddTransition(loco), 0.2f);
            landBack.AddCondition(AnimatorConditionMode.Less, -12f, "SignedSpeed");
            var landAir = Fixed(land.AddTransition(fall), 0.15f);
            landAir.AddCondition(AnimatorConditionMode.IfNot, 0f, "Grounded");

            // Leaving the ground without a jump (ledge, roof edge) or ending a punch / hit in the air.
            var locoToFall = Fixed(loco.AddTransition(fall), 0.2f);
            locoToFall.AddCondition(AnimatorConditionMode.IfNot, 0f, "Grounded");
            var locoToHover = Fixed(loco.AddTransition(hover), 0.15f);
            locoToHover.AddCondition(AnimatorConditionMode.If, 0f, "Hover");

            if (dash)
            {
                // Dash -> Locomotion only on the ground; in the air the boost ends into Hover / Fall.
                foreach (var t in dash.transitions)
                    if (t.destinationState == loco)
                    {
                        bool has = false;
                        foreach (var c in t.conditions) if (c.parameter == "Grounded") has = true;
                        if (!has) t.AddCondition(AnimatorConditionMode.If, 0f, "Grounded");
                    }
                foreach (var t in dash.transitions)
                    if (t.destinationState == hover || t.destinationState == fall) dash.RemoveTransition(t);
                var dashToHover = Fixed(dash.AddTransition(hover), 0.15f);
                dashToHover.AddCondition(AnimatorConditionMode.IfNot, 0f, "Dash");
                dashToHover.AddCondition(AnimatorConditionMode.If, 0f, "Hover");
                var dashToFall = Fixed(dash.AddTransition(fall), 0.2f);
                dashToFall.AddCondition(AnimatorConditionMode.IfNot, 0f, "Dash");
                dashToFall.AddCondition(AnimatorConditionMode.IfNot, 0f, "Grounded");
            }
            EditorUtility.SetDirty(ac);
        }
    }
}
