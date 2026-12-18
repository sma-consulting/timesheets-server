using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace sma.plan
{
	internal interface IUserRepo
	{

		User Create(User data);
		User Delete(string id);
		User Get(string id);
		User Find(string id);
		List<User> GetAll();
		Tuple<User, User> Update(User data);
		User GetByEmail(string email);

		// Replaces the user's privileges with these, in one write.
		void SetPrivileges(string userId, List<string> privileges);

		// Adds the privilege (User.Privileges) unless the user already has it.
		void AddPrivilege(string userId, string privilege);
	}
}
