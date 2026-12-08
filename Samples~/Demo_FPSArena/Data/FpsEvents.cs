using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    public readonly struct FpsKillEvent : IEvent
    {
        public readonly string Killer;
        public readonly string Victim;
        public readonly string WeaponName;
        public readonly bool IsHeadshot;

        public FpsKillEvent(string killer, string victim, string weapon, bool isHeadshot = false)
        {
            Killer = killer;
            Victim = victim;
            WeaponName = weapon;
            IsHeadshot = isHeadshot;
        }
    }

    public readonly struct FpsHitConfirmEvent : IEvent
    {
        public readonly int Damage;
        public readonly bool IsHeadshot;
        public readonly bool IsKill;

        public FpsHitConfirmEvent(int damage, bool isHeadshot, bool isKill)
        {
            Damage = damage;
            IsHeadshot = isHeadshot;
            IsKill = isKill;
        }
    }

    public readonly struct FpsPlayerDamagedEvent : IEvent
    {
        public readonly int Damage;
        public readonly Vector3 AttackerWorldPos;

        public FpsPlayerDamagedEvent(int damage, Vector3 attackerWorldPos)
        {
            Damage = damage;
            AttackerWorldPos = attackerWorldPos;
        }
    }

    public readonly struct FpsRoundPhaseEvent : IEvent
    {
        public readonly string PhaseName;
        public readonly int RoundNumber;
        public readonly float RemainingSeconds;

        public FpsRoundPhaseEvent(string phaseName, int round, float remaining)
        {
            PhaseName = phaseName;
            RoundNumber = round;
            RemainingSeconds = remaining;
        }
    }

    public readonly struct FpsScoreboardRow
    {
        public readonly string Name;
        public readonly bool IsPlayer;
        public readonly int Kills;
        public readonly int Deaths;
        public readonly int Score;
        public readonly bool IsAlive;

        public FpsScoreboardRow(string name, bool isPlayer, int kills, int deaths, int score, bool isAlive)
        {
            Name = name;
            IsPlayer = isPlayer;
            Kills = kills;
            Deaths = deaths;
            Score = score;
            IsAlive = isAlive;
        }
    }
}
