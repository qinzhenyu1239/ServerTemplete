using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [ProtoContract]
    public sealed class SignInRewardMessage
    {
        [ProtoMember(1)] public int itemId;
        [ProtoMember(2)] public long quantity;
    }

    [ProtoContract]
    public sealed class SignInItemBalanceMessage
    {
        [ProtoMember(1)] public int itemId;
        [ProtoMember(2)] public long quantity;
    }

    [ProtoContract]
    public sealed class SignInMilestoneMessage
    {
        [ProtoMember(1)] public int configId;
        [ProtoMember(2)] public int totalDays;
        [ProtoMember(3)] public int claimStatus;
        [ProtoMember(4)] public long unlockedAtUnix;
        [ProtoMember(5)] public long claimedAtUnix;
    }

    [ProtoContract]
    public sealed class SignInStateMessage
    {
        [ProtoMember(1)] public string businessDate;
        [ProtoMember(2)] public int year;
        [ProtoMember(3)] public int month;
        [ProtoMember(4)] public List<int> signedDays = new();
        [ProtoMember(5)] public long lifetimeTotalDays;
        [ProtoMember(6)] public List<SignInMilestoneMessage> milestones = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetSignInStateReq)]
    public sealed class ReqGetSignInState : Message { }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetSignInStateRes)]
    public sealed class ResGetSignInState : Message
    {
        [ProtoMember(1, IsRequired = true)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public SignInStateMessage state;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMakeUpSignInReq)]
    public sealed class ReqMakeUpSignIn : Message
    {
        [ProtoMember(1, IsRequired = true)] public string targetDate;
        [ProtoMember(2, IsRequired = true)] public string operationId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMakeUpSignInRes)]
    public sealed class ResMakeUpSignIn : Message
    {
        [ProtoMember(1, IsRequired = true)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public SignInStateMessage state;
        [ProtoMember(5)] public List<SignInRewardMessage> rewards = new();
        [ProtoMember(6)] public List<SignInItemBalanceMessage> itemBalances = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimTotalSignInReq)]
    public sealed class ReqClaimTotalSignIn : Message
    {
        [ProtoMember(1, IsRequired = true)] public int milestoneId;
        [ProtoMember(2, IsRequired = true)] public string operationId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimTotalSignInRes)]
    public sealed class ResClaimTotalSignIn : Message
    {
        [ProtoMember(1, IsRequired = true)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public SignInStateMessage state;
        [ProtoMember(5)] public List<SignInRewardMessage> rewards = new();
        [ProtoMember(6)] public List<SignInItemBalanceMessage> itemBalances = new();
    }
}
