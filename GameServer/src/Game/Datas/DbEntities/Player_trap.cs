using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家陷阱解锁和等级
    ///</summary>
    public partial class Player_trap
    {
           public Player_trap(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:Trap.TrapID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int trap_id {get;set;}

           /// <summary>
           /// Desc:当前陷阱等级
           /// Default:1
           /// Nullable:False
           /// </summary>           
           public ushort level {get;set;}

           /// <summary>
           /// Desc:首次解锁时间
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime unlocked_at {get;set;}

           /// <summary>
           /// Desc:
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime updated_at {get;set;}

    }
}
