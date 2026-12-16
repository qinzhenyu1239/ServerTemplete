using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///
    ///</summary>
    public partial class Player
    {
           public Player(){


           }
           /// <summary>
           /// Desc:playerId
           /// Default:10000
           /// Nullable:False
           /// </summary>           
           public long id {get;set;}

           /// <summary>
           /// Desc:账号ID
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long accountId {get;set;}

           /// <summary>
           /// Desc:用户名字
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string name {get;set;}

           /// <summary>
           /// Desc:头像ID，0表示未设置
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int avatarId {get;set;}

           /// <summary>
           /// Desc:创建角色Unix秒时间戳，0表示未知
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long createTime {get;set;}

           /// <summary>
           /// Desc:账号的状态
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int status {get;set;}

           /// <summary>
           /// Desc:基地等级
           /// Default:1
           /// Nullable:False
           /// </summary>           
           public int baseLevel {get;set;}

           /// <summary>
           /// Desc:当前基地等级内的剩余经验
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long base_exp {get;set;}

           /// <summary>
           /// Desc:主线关卡章节编号
           /// Default:1
           /// Nullable:False
           /// </summary>           
           public int mainStage {get;set;}

           /// <summary>
           /// Desc:共鸣等级
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public int resonanceLevel {get;set;}

           /// <summary>
           /// Desc:最后完成的新手引导步骤ID，-1表示未开始
           /// Default:-1
           /// Nullable:False
           /// </summary>           
           public int last_completed_guide_step {get;set;}

           /// <summary>
           /// Desc:共鸣经验
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long resonance_exp {get;set;}

           /// <summary>
           /// Desc:创建角色时的普通道具及宝石实例快照
           /// Default:
           /// Nullable:True
           /// </summary>           
           public string initial_items_json {get;set;}

    }
}
