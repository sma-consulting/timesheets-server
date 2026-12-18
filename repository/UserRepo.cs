using MongoDB.Driver;
using sma.plan;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace sma.plan
{
	internal class UserRepo: DatabaseRepo<User>, IUserRepo
	{
		public User GetByEmail(string email)
		{
			return DBCollection.Find(u => u.Email == email).FirstOrDefault();
		}

		public void SetPrivileges(string userId, List<string> privileges)
		{
			DBCollection.UpdateOne(u => u.Id == userId, Builders<User>.Update.Set(u => u.Privileges, privileges));
		}

		// One write, and only when the user doesn't have it yet.
		public void AddPrivilege(string userId, string privilege)
		{
			var filter = Builders<User>.Filter.Eq(u => u.Id, userId)
				& Builders<User>.Filter.Not(Builders<User>.Filter.AnyEq(u => u.Privileges, privilege));
			DBCollection.UpdateOne(filter, Builders<User>.Update.AddToSet(u => u.Privileges, privilege));
		}
	}
}
