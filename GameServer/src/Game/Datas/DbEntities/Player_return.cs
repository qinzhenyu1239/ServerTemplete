using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家回归及分版领奖记录
    ///</summary>
    public partial class Player_return
    {
           public Player_return(){


           }
           /// <summary>
           /// Desc:角色ID
           /// Default:
           /// Nullable:False
           /// </summary>
           public long player_id {get;set;}

           /// <summary>
           /// Desc:回归版本，0为首次登录基线
           /// Default:0
           /// Nullable:False
           /// </summary>
           public uint version {get;set;}

           /// <summary>
           /// Desc:最近一次成功登录游戏服的时间（UTC）
           /// Default:
           /// Nullable:False
           /// </summary>
           public DateTime last_login_at {get;set;}

           /// <summary>
           /// Desc:回归批次ID，0表示尚未触发
           /// Default:0
           /// Nullable:False
           /// </summary>
           public long return_id {get;set;}

           /// <summary>
           /// Desc:本轮回归触发时间（UTC）
           /// Default:
           /// Nullable:True
           /// </summary>
           public DateTime? return_at {get;set;}

           /// <summary>
           /// Desc:本轮奖励是否已领取
           /// Default:true
           /// Nullable:False
           /// </summary>
           public bool is_claimed {get;set;}

           /// <summary>
           /// Desc:本轮配置快照，领取后同时保存操作ID及实际到账、溢出明细
           /// Default:
           /// Nullable:True
           /// </summary>
           public string reward_json {get;set;}

           /// <summary>
           /// Desc:本轮领奖时间（UTC）
           /// Default:
           /// Nullable:True
           /// </summary>
           public DateTime? claimed_at {get;set;}

    }
}
