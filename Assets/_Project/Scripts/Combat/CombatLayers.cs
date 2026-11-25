namespace CowMeat.Combat
{
    /// <summary>Layer indices (ProjectSettings/TagManager) and common masks for combat queries.</summary>
    public static class CombatLayers
    {
        public const int Default = 0;
        public const int IgnoreRaycast = 2;
        public const int Building = 8;
        public const int Ground = 9;
        public const int Debris = 10;
        public const int Player = 11;
        public const int Kaiju = 12;

        /// <summary>Hit colliders of the robot / kaiju.</summary>
        public const int PlayerMask = 1 << Player;
        public const int KaijuMask = 1 << Kaiju;

        /// <summary>City geometry: section buildings, destructible pieces (Default), ground.</summary>
        public const int WorldMask = (1 << Default) | (1 << Building) | (1 << Ground);

        /// <summary>Mask for attacks fired BY the player (never hits the player itself).</summary>
        public const int PlayerAttackMask = WorldMask | KaijuMask;

        /// <summary>Mask for attacks fired BY the kaiju (never hits the kaiju itself).</summary>
        public const int KaijuAttackMask = WorldMask | PlayerMask;
    }
}
