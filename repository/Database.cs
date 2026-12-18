using MongoDB.Driver;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace sma.plan
{
    internal class Database
    {
        private static readonly Lazy<Database> lazy = new (() => new Database());

        private readonly MongoDatabaseBase database;

        private Database() 
        {
            var connectionString = System.Environment.GetEnvironmentVariable("DATABASE_CONNECTION", EnvironmentVariableTarget.Process);
            var connectionDB = System.Environment.GetEnvironmentVariable("DATABASE_NAME", EnvironmentVariableTarget.Process);

            var settings = MongoClientSettings.FromConnectionString(connectionString);
            if (DbLog.Enabled)
            {
                // Every read and write, with its data, to Blob Storage (see DbLog).
                settings.ClusterConfigurator = DbLog.Subscribe;
            }

            var mongoClient = new MongoClient(settings);
            database = (MongoDatabaseBase)mongoClient.GetDatabase(connectionDB);
        }

        private static MongoDatabaseBase DB { get { return lazy.Value.database; } }

        public static MongoCollectionBase<T> GetCollection<T>() where T : GeneralModel
        {
            return (MongoCollectionBase<T>)DB.GetCollection<T>(typeof(T).Name);
        }

        // Another collection than the class's own, read as T - for a partial
        // view of its documents, such as LegacyProjectFinancials on Project.
        public static MongoCollectionBase<T> GetCollection<T>(string name) where T : GeneralModel
        {
            return (MongoCollectionBase<T>)DB.GetCollection<T>(name);
        }
    }
}
