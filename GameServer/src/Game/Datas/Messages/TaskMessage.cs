using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class TaskProgressScope
    {
        [WireField(1)] public int category;
        [WireField(2)] public long periodId;
        [WireField(3)] public long cycleStartAt;
        [WireField(4)] public int openDay;
        [WireField(5)] public List<TaskProgressEntry> entries = new();
    }

    [WireMessage]
    public sealed class TaskProgressState
    {
        [WireField(9)] public long cycleStartAt;
        [WireField(1)] public int taskId;
        [WireField(2)] public int category;
        [WireField(3)] public long periodId;
        [WireField(4)] public long progress;
        [WireField(5)] public long target;
        [WireField(6)] public int state;
        [WireField(7)] public int day;
        [WireField(8)] public List<ItemRewardMessage> rewards = new();
    }

    [WireMessage]
    public sealed class ActivityRewardState
    {
        [WireField(1)] public int rewardId;
        [WireField(2)] public int itemId;
        [WireField(3)] public long requiredPoints;
        [WireField(4)] public long points;
        [WireField(5)] public int state;
        [WireField(6)] public List<ItemRewardMessage> rewards = new();
    }

    [WireMessage]
    public sealed class TaskActivityState
    {
        [WireField(9)] public bool reuseTasks;
        [WireField(10)] public List<TaskProgressGroup> groups = new();
        [WireField(11)] public bool localRewards;
        [WireField(8)] public long cycleStartAt;
        [WireField(1)] public int activityId;
        [WireField(2)] public int activityType;
        [WireField(3)] public long periodId;
        [WireField(4)] public int openDay;
        [WireField(5)] public long endsAtUnix;
        [WireField(6)] public List<TaskProgressState> tasks = new();
        [WireField(7)] public List<ActivityRewardState> rewards = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpdateTaskProgressReq)]
    public sealed class ReqUpdateTaskProgress : Message
    {
        [WireField(2)] public string operationId;
        [WireField(4)] public Dictionary<int, long> taskProgress = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpdateTaskProgressRes)]
    public sealed class ResUpdateTaskProgress : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public List<TaskProgressState> tasks = new();
    }

    [WireMessage]
    public sealed class TaskProgressEntry
    {
        // Compact task groups use this default. Omitted progress is zero, omitted state is in progress.
        public const int DefaultState = 2;
        [WireField(1)] public int taskId;
        [WireField(2)] public long? progress;
        [WireField(3)] public int? state;
    }

    [WireMessage]
    public sealed class TaskProgressGroup
    {
        [WireField(1)] public int category;
        [WireField(2)] public long periodId;
        [WireField(3)] public long cycleStartAt;
        [WireField(4)] public int day;
        [WireField(5)] public List<TaskProgressEntry> entries = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTaskProgressReq)]
    public sealed class ReqGetTaskProgress : Message
    {
        [WireField(4)] public bool sparse;
        [WireField(3)] public bool compact;
        [WireField(2)] public int taskId;
        [WireField(1)] public int category;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTaskProgressRes)]
    public sealed class ResGetTaskProgress : Message
    {
        [WireField(5)] public List<TaskProgressScope> scopes = new();
        [WireField(6)] public long? snapshotStamp;
        [WireField(4)] public List<TaskProgressGroup> groups = new();
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public List<TaskProgressState> tasks = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimTaskRewardReq)]
    public sealed class ReqClaimTaskReward : Message
    {
        [WireField(5)] public long cycleStartAt;
        [WireField(1)] public int category;
        [WireField(2)] public long periodId;
        [WireField(3)] public int taskId;
        [WireField(4)] public string operationId;
        [WireField(14)] public long inventoryVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimTaskRewardRes)]
    public sealed class ResClaimTaskReward : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public List<ItemRewardMessage> rewards = new();
        [WireField(4)] public List<PlayerItemMessage> inventoryChanges = new();
        [WireField(14)] public ResGetPlayerItems inventory;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetActivityProgressReq)]
    public sealed class ReqGetActivityProgress : Message
    {
        [WireField(3)] public bool compact;
        [WireField(4)] public long taskStamp;
        [WireField(2)] public int activityId;
        [WireField(1)] public int activityType;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetActivityProgressRes)]
    public sealed class ResGetActivityProgress : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public List<TaskActivityState> activities = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimActivityRewardReq)]
    public sealed class ReqClaimActivityReward : Message
    {
        [WireField(5)] public long cycleStartAt;
        [WireField(1)] public int activityType;
        [WireField(2)] public long periodId;
        [WireField(3)] public int rewardId;
        [WireField(4)] public string operationId;
        [WireField(14)] public long inventoryVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimActivityRewardRes)]
    public sealed class ResClaimActivityReward : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public List<ItemRewardMessage> rewards = new();
        [WireField(4)] public List<PlayerItemMessage> inventoryChanges = new();
        [WireField(14)] public ResGetPlayerItems inventory;
    }
}
