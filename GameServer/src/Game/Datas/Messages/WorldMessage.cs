using Framework.Core.Serializer;
using Framework.Core.Utils;
using Newtonsoft.Json;
using NLog.Config;

namespace Game.Datas.Messages
{
    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.ePlayerSpawnReq)]
    public class ReqPlayerSpawn : Message
    {
        [WireField(1)]
        public int SpawnPoint; // 玩家在第一个出生点，-1，由服务器决定;
    }



    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.ePlayerSpawnRes)]
    public class ResPlayerSpawn : Message
    {
        [WireField(1)]
        public int status;


        [WireField(2)]
        public int worldId; // 玩家在当前游戏世界中的Id;
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eNavToDstReq)]
    public class ReqNavToDst : Message
    {
        [WireField(1)]
        public float x;

        [WireField(2)]
        public float y;

        [WireField(3)]
        public float z;
    }



    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eNavToDstRes)]
    public class ResNavToDst : Message
    {
        [WireField(1)]
        public int worldId; // 表示你是哪个玩家

        [WireField(2)]
        public float x;

        [WireField(3)]
        public float y;

        [WireField(4)]
        public float z;

        [WireField(5)]
        public float speed;


    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eNavInDirReq)]
    public class ReqNavInDir : Message
    {
        [WireField(1)]
        public int dirx;

        [WireField(2)]
        public int diry;
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eNavInDirRes)]
    public class ResNavInDir : Message
    {
        
        [WireField(1)]
        public int worldId; // 表示你是哪个玩家

        [WireField(2)]
        public int dirx;

        [WireField(3)]
        public int diry;

        [WireField(4)]
        public float speed;

    }

    [WireMessage]
    public class CharactorInfo {
        [WireField(1)]
        public string unick;

        [WireField(2)]
        public int job;

        [WireField(3)]
        public int sex;

        [WireField(4)]
        public int charactorId; // -1, 200001, 20002,
    }

    [WireMessage]
    public class CharactorTransform {
        [WireField(1)]
        public float[] pos; // public float[] pos = new float[3];不能直接new, 解码的时候解码C#解码不到

        [WireField(2)]
        public float[] eulerAngles; //  public float[] eulerAngles = new float[3];
    }

    [WireMessage]
    public class SyncStatusData
    {
        [WireField(1)]
        public int status; 

        // 其它数据，如果你需要，加入即可...
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eSyncCharactorRes)]
    public class ResSyncCharactorStatus : Message
    {
        [WireField(1)]
        public int worldId; // 玩家在世界里面的Id;

        [WireField(2)]
        public CharactorTransform transform; // 玩家在世界的位置;

        [WireField(3)]
        public SyncStatusData statusData; // 玩家要同步过去的状态数据与关键信息;
    }

    [WireMessage]
    public class ArrivedCharactor {
        [WireField(1)]
        public int worldId; // 玩家在世界里面的Id;

        [WireField(2)]
        public CharactorInfo chInfo; // 玩家在世界里面的Id;

        [WireField(3)]
        public CharactorTransform transform; // 玩家在世界的位置;

        [WireField(4)]
        public int status; //玩家的状态; 
        // 战斗数据，如: 血，蓝,玩家的状态，攻击，行走, 后续再加...
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eEnterAOIRes)]
    public class ResEnterAOI : Message
    {
        [WireField(1)]
        public ArrivedCharactor[] charactors; // 开放世界可能有很多玩家一起过来了，用数组;
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eLeaveAOIRes)]
    public class ResLeaveAOI : Message
    {
        [WireField(1)]
        public int[] leavePlayers; // 开放世界可能有很多玩家一起离开了，用数组;
    }



}

