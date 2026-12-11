using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [ProtoContract]
    public sealed class TaskProgressState
    {
        [ProtoMember(9)] public long cycleStartAt;
        [ProtoMember(1)] public int taskId;
        [ProtoMember(2)] public int category;
        [ProtoMember(3)] public long periodId;
        [ProtoMember(4)] public long progress;
        [ProtoMember(5)] public long target;
        [ProtoMember(6)] public int state;
        [ProtoMember(7)] public int day;
        [ProtoMember(8)] public List<ItemRewardMessage> rewards = new();
    }

    [ProtoContract]
    public sealed class ActivityRewardState
    {
        [ProtoMember(1)] public int rewardId;
        [ProtoMember(2)] public int itemId;
        [ProtoMember(3)] public long requiredPoints;
        [ProtoMember(4)] public long points;
        [ProtoMember(5)] public int state;
        [ProtoMember(6)] public List<ItemRewardMessage> rewards = new();
    }

    [ProtoContract]
    public sealed class TaskActivityState
    {
        [ProtoMember(8)] public long cycleStartAt;
        [ProtoMember(1)] public int activityId;
        [ProtoMember(2)] public int activityType;
        [ProtoMember(3)] public long periodId;
        [ProtoMember(4)] public int openDay;
        [ProtoMember(5)] public long endsAtUnix;
        [ProtoMember(6)] public List<TaskProgressState> tasks = new();
        [ProtoMember(7)] public List<ActivityRewardState> rewards = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpdateTaskProgressReq)]
    public sealed class ReqUpdateTaskProgress : Message
    {
        [ProtoMember(2)] public string operationId;
        [ProtoMember(4)] public Dictionary<int, long> taskProgress = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpdateTaskProgressRes)]
    public sealed class ResUpdateTaskProgress : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public List<TaskProgressState> tasks = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTaskProgressReq)]
    public sealed class ReqGetTaskProgress : Message
    {
        [ProtoMember(2)] public int taskId;
        [ProtoMember(1)] public int category;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTaskProgressRes)]
    public sealed class ResGetTaskProgress : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public List<TaskProgressState> tasks = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimTaskRewardReq)]
    public sealed class ReqClaimTaskReward : Message
    {
        [ProtoMember(5)] public long cycleStartAt;
        [ProtoMember(1)] public int category;
        [ProtoMember(2)] public long periodId;
        [ProtoMember(3)] public int taskId;
        [ProtoMember(4)] public string operationId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimTaskRewardRes)]
    public sealed class ResClaimTaskReward : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public List<ItemRewardMessage> rewards = new();
        [ProtoMember(4)] public List<PlayerItemMessage> inventoryChanges = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetActivityProgressReq)]
    public sealed class ReqGetActivityProgress : Message
    {
        [ProtoMember(2)] public int activityId;
        [ProtoMember(1)] public int activityType;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetActivityProgressRes)]
    public sealed class ResGetActivityProgress : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public List<TaskActivityState> activities = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimActivityRewardReq)]
    public sealed class ReqClaimActivityReward : Message
    {
        [ProtoMember(5)] public long cycleStartAt;
        [ProtoMember(1)] public int activityType;
        [ProtoMember(2)] public long periodId;
        [ProtoMember(3)] public int rewardId;
        [ProtoMember(4)] public string operationId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimActivityRewardRes)]
    public sealed class ResClaimActivityReward : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public List<ItemRewardMessage> rewards = new();
        [ProtoMember(4)] public List<PlayerItemMessage> inventoryChanges = new();
    }
}
