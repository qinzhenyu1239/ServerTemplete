using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家元素反应图鉴解锁记录
    ///</summary>
    public partial class Player_elemental_reaction
    {
           public Player_elemental_reaction(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>
           public long player_id {get;set;}

           /// <summary>
           /// Desc:ElementalReaction.ID
           /// Default:
           /// Nullable:False
           /// </summary>
           public int reaction_id {get;set;}

           /// <summary>
           /// Desc:首次解锁时间
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>
           public DateTime unlocked_at {get;set;}

    }
}
