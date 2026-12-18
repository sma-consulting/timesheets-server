using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace sma.plan
{
	internal interface ITeamMemberRepo
	{
		TeamMember Create(TeamMember data);
		TeamMember Delete(string id);
		TeamMember Get(string id);
		TeamMember Find(string id);
		List<TeamMember> GetAll();
		Tuple<TeamMember, TeamMember> Update(TeamMember data);
		TeamMember GetByUserId(string userId);

		// Whether a team member with the id exists.
		bool Exists(string id);

		// The team member with only their id and user id (null when they have
		// no sign-in), or null when there's no such team member.
		TeamMember FindUserId(string id);

		// The team members with these ids.
		List<TeamMember> GetByIds(IEnumerable<string> ids);

		// The team members whose name contains the text, ignoring case - with
		// only their id and name.
		List<TeamMember> FindByName(string text);

		// How many team members have the role among their AssignedRoles.
		long CountWithRole(string projectRoleId);

		// The team members with a sign-in (planning placeholders have none), with
		// only their id, name and user id.
		List<TeamMember> GetStaff();
	}
}
