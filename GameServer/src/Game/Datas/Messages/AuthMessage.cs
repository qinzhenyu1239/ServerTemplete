using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [WireMessage]
    public class AccountInfo
    {
        [WireField(1)]
        public string unick;

        [WireField(2)]
        public int uface;

        [WireField(3)]
        public int uvip;

        [WireField(4)]
        public int isGuest;

    }

    [WireMessage]
    public class PlayerInfo
    {
        [WireField(1)]
        public string unick;

        [WireField(2)]
        public int hp;

        [WireField(3)]
        public int exp;

        [WireField(4)]
        public int mp;

        [WireField(5)]
        public int umoney;

        [WireField(6)]
        public int ucion;

        [WireField(7)]
        public int usex;


        [WireField(8)]
        public int hasBonues = 0;

        [WireField(9)]
        public int days = 0;

        [WireField(10)]
        public int loginBonues = 0;
        // ... 根据自己的游戏来加;
        // end...

    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eGuestLoginReq)]
    public class ReqGuestLogin : Message
    {
        [WireField(1)]
        public string guestKey;

        [WireField(2)]
        public int channal;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eGuestUpgradeReq)]
    public class ReqGuestUpgrade : Message
    {
        [WireField(1)]
        public string uname;

        [WireField(2)]
        public string upwd;

        [WireField(3)]
        public string unick;

        [WireField(4)]
        public string accessToken;
    }


    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eRegisterUserReq)]
    public class ReqRegisterUser : Message
    {
        [WireField(1)]
        public string uname;

        [WireField(2)]
        public string upwd;

        [WireField(3)]
        public int channal;
    }
    


    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eGuestLoginRes)]
    public class ResGuestLogin : Message
    {

        [WireField(1)]
        public int status;

        [WireField(2)]
        public AccountInfo uinfo = null;

        [WireField(3)]
        public long accountIdOrOpenId = 0;

        [WireField(4)]
        public string accessToken;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eGuestUpgradeRes)]
    public class ResGuestUpgrade : Message
    {

        [WireField(1)]
        public int status;

        [WireField(2)]
        public AccountInfo uinfo = null;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eRegisterUserRes)]
    public class ResRegisterUser : Message
    {
        [WireField(1)]
        public int status;   // 成功，失败;

        [WireField(2)]
        public string errorStr; // reason;
    }
    
    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eUserLoginReq)]
    public class ReqUserLogin : Message
    {
        [WireField(1)]
        public string uname;

        [WireField(2)]
        public string upwd;

        // Automatic login supplies this pair instead of uname/upwd.
        [WireField(3)] public long accountId;
        [WireField(4)] public string refreshToken;
    }
    
    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eUserLoginRes)]
    public class ResUserLogin : Message
    {

        [WireField(1)]
        public int status;

        [WireField(2)]
        public AccountInfo uinfo = null;

        [WireField(3)]
        public long accountIdOrOpenId = 0;

        [WireField(4)]
        public string accessToken;

        [WireField(5)] public string refreshToken;
        [WireField(6)] public long refreshTokenExpiresAtUnixSeconds;
        [WireField(7)] public long accessTokenExpiresAtUnixSeconds;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eIssueGameTicketReq)]
    public class ReqIssueGameTicket : Message
    {
        [WireField(1)]
        public string accessToken;

        [WireField(2)]
        public int serverId;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eIssueGameTicketRes)]
    public class ResIssueGameTicket : Message
    {
        [WireField(1)]
        public int status;

        [WireField(2)]
        public string gameTicket;

        [WireField(3)]
        public long expiresAtUnixSeconds;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eGameAuthenticateReq)]
    public class ReqGameAuthenticate : Message
    {
        [WireField(1)]
        public string gameTicket;

        [WireField(2)]
        public int serverId;

        [WireField(3)]
        public string clientVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eGameAuthenticateRes)]
    public class ResGameAuthenticate : Message
    {
        [WireField(1)]
        public int status;

        [WireField(2)]
        public long accountId;

        [WireField(3)]
        public string errorMessage;

        [WireField(4)]
        public bool autoSignedNow;

        [WireField(5)]
        public string signInBusinessDate;

        [WireField(6)]
        public int lastCompletedGuideStep = -1;

        [WireField(7)]
        public bool afkStartedNow;

        [WireField(8)]
        public bool returnPending;

        [WireField(9)]
        public bool returnStartedNow;

        [WireField(10)]
        public long returnId;

        [WireField(11)]
        public List<ItemRewardMessage> returnRewards = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eInvalidateAccountSessionReq)]
    public class ReqInvalidateAccountSession : Message
    {
        [WireField(1)]
        public long accountId;

        [WireField(2)]
        public long sessionVersion;

        [WireField(3)]
        public string sessionId;

        [WireField(4)]
        public long timestamp;

        [WireField(5)]
        public string nonce;

        [WireField(6)]
        public string signature;
    }


    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eUserLogoutReq)]
    public sealed class ReqUserLogout : Message
    {
        [WireField(1)] public string accessToken;
        [WireField(2)] public long accountId;
        [WireField(3)] public string refreshToken;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eUserLogoutRes)]
    public sealed class ResUserLogout : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eChangePasswordReq)]
    public sealed class ReqChangePassword : Message
    {
        [WireField(1)] public string accessToken;
        [WireField(2)] public string oldPassword;
        [WireField(3)] public string newPassword;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eChangePasswordRes)]
    public sealed class ResChangePassword : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eCancelAccountReq)]
    public sealed class ReqCancelAccount : Message
    {
        [WireField(1)] public string accessToken;
        [WireField(2)] public string password;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eCancelAccountRes)]
    public sealed class ResCancelAccount : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
    }
}
