// SPDX-License-Identifier: AGPL-3.0-only
// Derived from BotControllerApi 0.9.2, (c) XBribo and contributors
// https://github.com/XBribo/CS2-Bot-Controller
// Modified by Manatros, 2026-12: reduced to a compile-time stub (interfaces, enums and structs only).
//
// See src/BotControllerApi.Stub/LICENSE for the full AGPL-3.0-only license text.
// Excluded from runtime output (Private=false, ExcludeAssets=runtime in HumanBots.csproj)
// and never packaged or deployed; servers load the upstream BotControllerApi.dll at runtime.
//
// Based on BotControllerApi 0.9.2 (assembly version 1.0.0.0). Signatures, enum values and struct
// field order must match the real DLL exactly.
using System;
using System.Runtime.InteropServices;

namespace BotControllerApi;

public interface IBotControllerApi
{
    int ApiVersion { get; }
    bool Lock(int slot, LockKind kind);
    bool Lock(int slot, LockTarget target);
    bool Unlock(int slot, LockKind kind);
    bool UnlockAll(LockKind kind);
    bool IsLocked(int slot, LockKind kind);
    LockTarget GetWeaponLock(int slot);
    bool StartRecord(int slot);
    bool StopRecord(int slot);
    int RecordedTickCount(int slot);
    (ReplayTick[] ticks, SubtickMove[] subs) GetRecordedMotion(int slot);
    (ReplayTick[] ticks, SubtickMove[] subs, ReplayCommandFrame[] commands) GetRecordedMotionExtended(int slot);
    byte[] GetRecordedInputHistory(int slot);
    bool LoadReplay(int slot, ReplayTick[] ticks, SubtickMove[] subs, ReplayCommandFrame[] commands);
    bool LoadReplay(int slot, ReplayTick[] ticks, SubtickMove[] subs, ReplayCommandFrame[] commands, byte[]? inputHistory = null);
    bool TransferRecordingToReplay(int srcSlot, int dstSlot);
    bool SetReplayPawn(int slot, IntPtr pawn);
    bool StartReplay(int slot, bool loop = false);
    bool StopReplay(int slot);
    int ReplayCursor(int slot);
    int ReplayTotal(int slot);
    bool IsReplaying(int slot);
    bool TryGetReplayTick(int slot, out ReplayTick tick);
    bool SwitchBotWeapon(int slot, int defIndex);
    int BotActiveWeaponDef(int slot);
    long InjectUsercmd(int slot, ulong buttonMask, int durationMs = 0);
    bool CancelUsercmdInjection(int slot, long injectionId);
    long StartUsercmdMovement(int slot, float forwardMove, float leftMove);
    bool UpdateUsercmdMovement(int slot, long movementId, float forwardMove, float leftMove);
    bool CancelUsercmdMovement(int slot, long movementId);
    bool SuppressUsercmd(int slot, ulong buttonMask, int durationMs);
    long StartUsercmdSuppression(int slot, ulong buttonMask);
    bool CancelUsercmdSuppression(int slot, long suppressionId);
    bool GetBotProfile(int slot, out BotProfileData profile);
    bool GetBotProfileName(int slot, out string name);
    bool SetBotProfile(int slot, in BotProfilePatch patch);
    bool SetBuyPlan(int slot, string aliases);
    bool SetRoundBuyPlan(int slot, uint pawnHandle, string aliases) => false;
    bool SetBuySkip(int slot);
    bool ClearBuyPlan(int slot);
    bool ClearAllBuyPlans();
    int BuyPlanItemCount(int slot);
    bool CanSendVoice();
    int GetVoiceStatus();
    int SendVoiceFrame(int recipientSlot, int senderClient, ulong senderXuid, byte[] audio, int audioBytes,
        int sampleRate, float voiceLevel, int sequenceBytes, int sectionNumber, int uncompressedSampleOffset,
        uint numPackets, uint[] packetOffsets, int packetOffsetCount, int tick, int audibleMask);
}

public enum LockKind
{
    All = 0,
    Aim = 1,
    Weapon = 2,
}

public enum LockTarget
{
    None = 0,
    Slot1 = 1,
    Slot2 = 2,
    Slot3 = 3,
    Slot4 = 4,
    Slot5 = 5,
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct MovementSnapshot
{
    public float OriginX, OriginY, OriginZ;
    public float VelX, VelY, VelZ;
    public float Pitch, Yaw, Roll;
    public uint EntityFlags;
    public byte MoveType, Pad0, Pad1, Pad2;
    public ulong Buttons, Buttons1, Buttons2;
    public float DuckAmount, DuckSpeed;
    public float LadderNormalX, LadderNormalY, LadderNormalZ;
    public byte Ducked, Ducking, DesiresDuck, ActualMoveType;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct ReplayTick
{
    public MovementSnapshot Pre, Post;
    public int WeaponDefIndex;
    public uint NumSubtick, EventFlags;
    public int EventWeaponDefIndex;
    public uint EventDropVectorFlags;
    public float EventDropTargetX, EventDropTargetY, EventDropTargetZ;
    public float EventDropVelocityX, EventDropVelocityY, EventDropVelocityZ;
    public float EventDropReleaseX, EventDropReleaseY, EventDropReleaseZ;
    public float EventDropReleaseQuatX, EventDropReleaseQuatY, EventDropReleaseQuatZ, EventDropReleaseQuatW;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct SubtickMove
{
    public float When;
    public ulong Button;
    public float Pressed, AnalogForward, AnalogLeft, PitchDelta, YawDelta;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct ReplayCommandFrame
{
    public float ForwardMove, LeftMove, UpMove;
    public float Pitch, Yaw, Roll;
    public ulong Buttons, Buttons1, Buttons2;
    public int MouseDx, MouseDy, WeaponSelect;
    public uint Fields;
    public byte LeftHandDesired, Pad0, Pad1, Pad2;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct BotProfileData
{
    public float Aggression, Skill, Teamwork, ReactionTime, AttackDelay;
    public float LookAccelAtk, LookStiffAtk, LookDampAtk;
    public int Cost, Difficulty, WeaponPrefCount;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
    public ushort[] WeaponPref;
}

[Flags]
public enum BotProfileFields : uint
{
    None = 0,
    Skill = 1,
    ReactionTime = 2,
    AttackDelay = 4,
    LookAccelNormal = 8,
    LookStiffNormal = 16,
    LookDampNormal = 32,
    LookAccelAtk = 64,
    LookStiffAtk = 128,
    LookDampAtk = 256,
    Aggression = 512,
    Teamwork = 1024,
    AimFocusInitial = 2048,
    AimFocusDecay = 4096,
    AimFocusOffsetScale = 8192,
    AimFocusInterval = 16384,
    VoicePitch = 32768,
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct BotProfilePatch
{
    public BotProfileFields Fields;
    public float Skill, ReactionTime, AttackDelay;
    public float LookAccelNormal, LookStiffNormal, LookDampNormal;
    public float LookAccelAtk, LookStiffAtk, LookDampAtk;
    public float Aggression, Teamwork;
    public float AimFocusInitial, AimFocusDecay, AimFocusOffsetScale, AimFocusInterval;
    public int VoicePitch;
}
