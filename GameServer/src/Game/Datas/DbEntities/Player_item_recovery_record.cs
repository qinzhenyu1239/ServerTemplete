using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///
    ///</summary>
    public partial class Player_item_recovery_record
    {
           public Player_item_recovery_record(){


           }
           /// <summary>
           /// Desc:
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long id {get;set;}

           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:1自然恢复 2每日补充 3每日清零 4每周清零 5每月清零
           /// Default:
           /// Nullable:False
           /// </summary>           
           public byte recovery_type {get;set;}

           /// <summary>
           /// Desc:同类结算的实际道具变化快照
           /// Default:
           /// Nullable:False
           /// </summary>           
           public string item_changes_json {get;set;}

           /// <summary>
           /// Desc:实际结算时间 UTC
           /// Default:
           /// Nullable:False
           /// </summary>           
           public DateTime created_at {get;set;}

    }
}
