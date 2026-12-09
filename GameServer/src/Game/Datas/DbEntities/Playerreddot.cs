using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家红点状态
    ///</summary>
    public partial class Playerreddot
    {
           public Playerreddot(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long playerId {get;set;}

           /// <summary>
           /// Desc:红点叶子节点ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int nodeId {get;set;}

           public long instanceId {get;set;}

           /// <summary>
           /// Desc:0隐藏，1显示
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public byte isActive {get;set;}

           /// <summary>
           /// Desc:已查看提示版本
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long seenVersion {get;set;}

           /// <summary>
           /// Desc:更新时间，Unix秒
           /// Default:0
           /// Nullable:False
           /// </summary>           
           public long updateTime {get;set;}

    }
}
