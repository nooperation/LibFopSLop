using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>
    /// Pins the Edit window's per-field gating: move/rotate need CanMove, size and every other
    /// property need CanModify, and a multi-root selection needs the right on every root.
    /// </summary>
    public sealed class ObjectEditPermissionsTests
    {
        private static readonly Guid s_self = Guid.Parse("11111111-1111-1111-1111-111111111111");
        private static readonly Guid s_group = Guid.Parse("22222222-2222-2222-2222-222222222222");
        private static readonly Guid s_other = Guid.Parse("33333333-3333-3333-3333-333333333333");

        [Fact]
        public void MoveAndModifyAreSeparateRights()
        {
            var movable = Snapshot(ObjectFlags.CanMove, s_other);
            var move = ObjectEditPermissions.For(movable, null, s_self, Guid.Empty);
            Assert.True(move.CanMove);
            Assert.False(move.CanModify);
            Assert.False(move.CanLock);

            var modifiable = Snapshot(ObjectFlags.CanModify | ObjectFlags.OwnedByYou, s_self);
            var modify = ObjectEditPermissions.For(modifiable, null, s_self, Guid.Empty);
            Assert.False(modify.CanMove);
            Assert.True(modify.CanModify);
            Assert.True(modify.CanLock);

            // Owning an object does not imply its modify bit is set.
            var ownedOnly = Snapshot(ObjectFlags.OwnedByYou, s_self);
            Assert.False(ObjectEditPermissions.For(ownedOnly, null, s_self, Guid.Empty).CanModify);
        }

        [Fact]
        public void StaleFlagsFallBackToTheOwnerPermissions()
        {
            var snapshot = Snapshot(ObjectFlags.None, s_self);
            var properties = Properties(
                snapshot.Id,
                owner: s_self,
                group: Guid.Empty,
                ownerMask: ObjectPermissionBits.Move | ObjectPermissionBits.Modify,
                groupMask: ObjectPermissionBits.None);

            var permissions = ObjectEditPermissions.For(snapshot, properties, s_self, Guid.Empty);
            Assert.True(permissions.CanMove);
            Assert.True(permissions.CanModify);
            Assert.True(permissions.OwnedByYou);
        }

        [Fact]
        public void ActiveGroupsContributeMoveAndModifyButNotOwnership()
        {
            var snapshot = Snapshot(ObjectFlags.None, s_other);
            var properties = Properties(
                snapshot.Id,
                owner: s_other,
                group: s_group,
                ownerMask: ObjectPermissionBits.None,
                groupMask: ObjectPermissionBits.Move);

            var permissions = ObjectEditPermissions.For(snapshot, properties, s_self, s_group);
            Assert.True(permissions.CanMove);
            Assert.False(permissions.CanModify);
            Assert.False(permissions.OwnedByYou);
            Assert.False(permissions.CanLock);
        }

        [Fact]
        public void CombineRequiresTheRightOnEveryRoot()
        {
            var first = Snapshot(ObjectFlags.CanMove | ObjectFlags.CanModify, s_self);
            var second = Snapshot(ObjectFlags.CanMove, s_other);

            var permissions = ObjectEditPermissions.Combine([first, second], null, s_self, Guid.Empty);
            Assert.True(permissions.CanMove);
            Assert.False(permissions.CanModify);
            Assert.False(permissions.OwnedByYou);
        }

        [Fact]
        public void CombineOfNoRootsGrantsNothing()
        {
            var permissions = ObjectEditPermissions.Combine([], null, s_self, Guid.Empty);
            Assert.False(permissions.CanMove);
            Assert.False(permissions.CanModify);
            Assert.False(permissions.CanLock);
        }

        private static WorldObjectSnapshot Snapshot(ObjectFlags flags, Guid ownerId)
        {
            return new WorldObjectSnapshot(
                Guid.NewGuid(),
                0,
                1,
                0,
                null,
                null,
                null,
                flags,
                null)
            {
                OwnerId = ownerId,
                Pcode = 9,
            };
        }

        private static ObjectProperties Properties(
            Guid objectId,
            Guid owner,
            Guid group,
            ObjectPermissionBits ownerMask,
            ObjectPermissionBits groupMask)
        {
            return new ObjectProperties(
                objectId,
                Guid.Empty,
                owner,
                group,
                0,
                0,
                (uint)ownerMask,
                (uint)groupMask,
                0,
                0,
                0,
                0,
                0,
                0,
                Guid.Empty,
                Guid.Empty,
                Guid.Empty,
                Guid.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty);
        }
    }
}
