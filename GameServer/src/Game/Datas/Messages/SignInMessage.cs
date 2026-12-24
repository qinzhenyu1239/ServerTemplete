using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class SignInRewardMessage
    {
        [WireField(1)] public int itemId;
        [WireField(2)] public long quantity;
    }

    [WireMessage]
    public sealed class SignInItemBalanceMessage
    {
        [WireField(1)] public int itemId;
        [WireField(2)] public long quantity;
    }

    [WireMessage]
    public sealed class SignInMilestoneMessage
    {
        [WireField(1)] public int configId;
        [WireField(2)] public int totalDays;
        [WireField(3)] public int claimStatus;
        [WireField(4)] public long unlockedAtUnix;
        [WireField(5)] public long claimedAtUnix;
    }

    [WireMessage]
    public sealed class SignInStateMessage
    {
        [WireField(1)] public string businessDate;
        [WireField(2)] public int year;
        [WireField(3)] public int month;
        [WireField(4)] public List<int> signedDays = new();
        [WireField(5)] public long lifetimeTotalDays;
        [WireField(6)] public List<SignInMilestoneMessage> milestones = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetSignInStateReq)]
    public sealed class ReqGetSignInState : Message { }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetSignInStateRes)]
    public sealed class ResGetSignInState : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public SignInStateMessage state;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMakeUpSignInReq)]
    public sealed class ReqMakeUpSignIn : Message
    {
        [WireField(1)] public string targetDate;
        [WireField(2)] public string operationId;
        [WireField(14)] public long inventoryVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMakeUpSignInRes)]
    public sealed class ResMakeUpSignIn : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public SignInStateMessage state;
        [WireField(5)] public List<SignInRewardMessage> rewards = new();
        [WireField(6)] public List<SignInItemBalanceMessage> itemBalances = new();
        [WireField(7)] public int missingItemId;
        [WireField(14)] public ResGetPlayerItems inventory;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimTotalSignInReq)]
    public sealed class ReqClaimTotalSignIn : Message
    {
        [WireField(1)] public int milestoneId;
        [WireField(2)] public string operationId;
        [WireField(14)] public long inventoryVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimTotalSignInRes)]
    public sealed class ResClaimTotalSignIn : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public SignInStateMessage state;
        [WireField(5)] public List<SignInRewardMessage> rewards = new();
        [WireField(6)] public List<SignInItemBalanceMessage> itemBalances = new();
        [WireField(14)] public ResGetPlayerItems inventory;
    }
}
