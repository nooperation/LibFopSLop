using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ResidentPickerTests
    {
        private static readonly ResidentPickerEntry s_ann = new(Guid.NewGuid(), "Ann Example", "Friend, online");
        private static readonly ResidentPickerEntry s_bob = new(Guid.NewGuid(), "Bob Sample", "Nearby");

        private static ResidentPickerViewModel Create(
            ResidentPickerRequest? request = null,
            Func<string, CancellationToken, Task<IReadOnlyList<(Guid Id, string Name)>>>? search = null)
        {
            return new ResidentPickerViewModel(
                request ?? new ResidentPickerRequest("Title", "Hint", "Add"),
                [s_ann, s_bob],
                search ?? ((_, _) => Task.FromResult<IReadOnlyList<(Guid Id, string Name)>>([])));
        }

        [Fact]
        public void TypingFiltersKnownResidentsAndKeepsTheChoice()
        {
            var picker = Create();
            Assert.False(picker.CanAccept);
            picker.Rows[0].IsChosen = true;
            picker.Query = "sam bob";

            Assert.Equal(["Bob Sample"], picker.Rows.Select(row => row.Name));
            picker.Rows[0].IsChosen = true;
            picker.Query = string.Empty;

            Assert.All(picker.Rows, row => Assert.True(row.IsChosen));
            Assert.Equal([s_ann, s_bob], picker.Result.Residents);
            picker.Rows[0].IsChosen = false;
            Assert.Equal([s_bob], picker.Result.Residents);
            Assert.Contains("1 chosen: Bob Sample", picker.ChosenText);
        }

        [Fact]
        public async Task SearchShowsOthersButNeverTheExcluded()
        {
            var stranger = Guid.NewGuid();
            var present = Guid.NewGuid();
            var picker = Create(
                new ResidentPickerRequest("Title", "Hint", "Add") { Excluded = new HashSet<Guid> { present, s_bob.AgentId } },
                (_, _) => Task.FromResult<IReadOnlyList<(Guid Id, string Name)>>([(present, "Present"), (stranger, "Stranger"), (s_ann.AgentId, "ann")]));
            Assert.Equal([s_ann.Name], picker.Rows.Select(row => row.Name));

            picker.Query = "a";
            await picker.SearchAsync(CancellationToken.None);

            Assert.Equal(["Stranger", s_ann.Name], picker.Rows.Select(row => row.Name));
        }

        [Fact]
        public async Task SomebodyFoundAndChosenCanBeTakenOutAgain()
        {
            var picker = Create(search: (_, _) => Task.FromResult<IReadOnlyList<(Guid Id, string Name)>>([(Guid.NewGuid(), "Stranger")]));
            picker.Query = "stranger";
            await picker.SearchAsync(CancellationToken.None);
            picker.Rows[0].IsChosen = true;

            picker.Query = string.Empty;

            Assert.Equal([s_ann.Name, s_bob.Name, "Stranger"], picker.Rows.Select(row => row.Name));
            Assert.True(picker.Rows[2].IsChosen);
            picker.Rows[2].IsChosen = false;
            Assert.False(picker.CanAccept);
        }

        [Fact]
        public async Task AResultForAnOlderQueryIsDropped()
        {
            var reply = new TaskCompletionSource<IReadOnlyList<(Guid Id, string Name)>>();
            var picker = Create(search: (_, _) => reply.Task);
            picker.Query = "old";
            var searching = picker.SearchAsync(CancellationToken.None);
            picker.Query = "ann";
            reply.SetResult([(Guid.NewGuid(), "Old Result")]);
            await searching;

            Assert.Equal([s_ann.Name], picker.Rows.Select(row => row.Name));
            Assert.True(picker.CanSearch);
        }

        [Fact]
        public void TheMaximumIsKept()
        {
            var picker = Create(new ResidentPickerRequest("Title", "Hint", "Add") { Maximum = 1 });
            picker.Rows[0].IsChosen = true;
            picker.Rows[1].IsChosen = true;

            Assert.False(picker.Rows[1].IsChosen);
            Assert.Equal([s_ann], picker.Result.Residents);
            Assert.Contains("No more than 1", picker.Status);
        }

        [Fact]
        public void InvitableRolesFollowTheAssignPowers()
        {
            var owners = Guid.NewGuid();
            var officers = Guid.NewGuid();
            var helpers = Guid.NewGuid();
            GroupRoleRow[] roles = [Role(Guid.Empty, "Everyone"), Role(owners, "Owners"), Role(officers, "Officers"), Role(helpers, "Helpers")];
            var own = new HashSet<Guid> { helpers };

            Assert.Equal([Guid.Empty], Invitable(0, false));
            Assert.Equal([Guid.Empty, helpers], Invitable(GroupPowerCatalog.RoleAssignMemberLimited, false));
            Assert.Equal([Guid.Empty, officers, helpers], Invitable(GroupPowerCatalog.RoleAssignMember, false));
            Assert.Equal([Guid.Empty, owners, officers, helpers], Invitable(0, true));

            IEnumerable<Guid> Invitable(ulong powers, bool isOwner) =>
                GroupWindowViewModel.InvitableRoles(roles, powers, isOwner, owners, own).Select(option => option.Id);
        }

        private static GroupRoleRow Role(Guid id, string name) => new(new SimGroupRole(id, name, string.Empty, string.Empty, 0, 0));
    }
}
