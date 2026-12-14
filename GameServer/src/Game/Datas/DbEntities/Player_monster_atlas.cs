using System;
using System.Linq;
using System.Text;

namespace Game.Datas.DBEntities
{
    ///<summary>
    ///玩家怪物图鉴解锁记录
    ///</summary>
    public partial class Player_monster_atlas
    {
           public Player_monster_atlas(){


           }
           /// <summary>
           /// Desc:玩家ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public long player_id {get;set;}

           /// <summary>
           /// Desc:MonsterAtlas.ID
           /// Default:
           /// Nullable:False
           /// </summary>           
           public int atlas_id {get;set;}

           /// <summary>
           /// Desc:首次解锁时间
           /// Default:CURRENT_TIMESTAMP(6)
           /// Nullable:False
           /// </summary>           
           public DateTime unlocked_at {get;set;}

           /// <summary>
           /// Desc:已查看的图鉴提示版本
           /// Default:0
           /// Nullable:False
           /// </summary>
           public long seen_version {get;set;}

    }
}
