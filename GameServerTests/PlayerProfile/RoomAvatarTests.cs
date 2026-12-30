using Game.Core.EntityMgr;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using Game.Datas.Messages;
using Game.LogicServer;

namespace GameServerTests.PlayerProfile;

public sealed class RoomAvatarTests
{
    private sealed class TestRoom : RoundRoomMgr
    {
        public ResUserArrivedSeat SeatInfo(GM_PlayerEntity entity) =>
            GetUserArrivedSeatData(entity, entity.uRoomGame.seatId);
    }

    [Fact]
    public void SeatInfoUsesCurrentPlayerAvatarWithoutAnAccountRecord()
    {
        var room = new TestRoom();
        var entity = new GM_PlayerEntity();
        entity.uPlayer.playerInfo = new Player { id = 31, name = "Guest", avatarId = 9 };
        entity.uRoomGame.seatId = 2;

        var seat = room.SeatInfo(entity);
        Assert.Equal("Guest", seat.unick);
        Assert.Equal(2, seat.seatId);
        Assert.Equal(9, seat.uface);

        entity.uPlayer.playerInfo.avatarId = 0;
        Assert.Equal(0, room.SeatInfo(entity).uface);

        var rebound = new GM_PlayerEntity();
        rebound.uPlayer.playerInfo = new Player { id = 31, name = "Guest", avatarId = 17 };
        GM_EntityMgr.ResetForRebind(entity, rebound);
        var refreshed = room.SeatInfo(entity);
        Assert.Equal(17, refreshed.uface);
        Assert.Equal(2, refreshed.seatId);
    }
}
