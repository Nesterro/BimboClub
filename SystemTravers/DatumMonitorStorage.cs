using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace BimboClub
{
    internal sealed class DatumMonitorRecord
    {
        internal string SourceId;
        internal string HostId;
        internal string Name;
        internal string SourceGeometry;
        internal string HostGeometry;
        internal bool CopiedLevel;
        internal string Label => SourceGeometry.StartsWith("L|", StringComparison.Ordinal)
            ? $"Уровень «{Name}»" : $"Ось «{Name}»";
    }

    internal sealed class DatumMonitorStorage
    {
        private static readonly Guid StoreId = new Guid("40DD0F26-3FC0-4C3B-9118-F3D409CA15E8");
        private static readonly Guid RecordId = new Guid("7186B1F2-6B9B-46ED-952D-1D31F1AC4170");
        private readonly string _linkId;
        private DataStorage _element;

        internal List<DatumMonitorRecord> Records { get; } = new List<DatumMonitorRecord>();

        internal DatumMonitorStorage(Document document, string linkId)
        {
            _linkId = linkId;
            var schema = Schema.Lookup(StoreId);
            if (schema == null)
                return;

            using (var collector = new FilteredElementCollector(document))
            {
                foreach (var element in collector.OfClass(typeof(DataStorage)).WherePasses(new ExtensibleStorageFilter(StoreId)).Cast<DataStorage>())
                {
                    var data = element.GetEntity(schema);
                    if (data.Get<string>("LinkId") != linkId)
                        continue;
                    _element = element;
                    Records.AddRange(data.Get<IList<Entity>>("Datums").Select(row => new DatumMonitorRecord
                    {
                        SourceId = row.Get<string>("SourceId"),
                        HostId = row.Get<string>("HostId"),
                        Name = row.Get<string>("Name"),
                        SourceGeometry = row.Get<string>("SourceGeometry"),
                        HostGeometry = row.Get<string>("HostGeometry"),
                        CopiedLevel = row.Get<bool>("CopiedLevel")
                    }));
                    return;
                }
            }
        }

        internal void Save(Document document)
        {
            var rowSchema = Schema.Lookup(RecordId);
            if (rowSchema == null)
            {
                var builder = new SchemaBuilder(RecordId);
                builder.SetSchemaName("BimboClubMonitoredDatum");
                foreach (var field in new[] { "SourceId", "HostId", "Name", "SourceGeometry", "HostGeometry" })
                    builder.AddSimpleField(field, typeof(string));
                builder.AddSimpleField("CopiedLevel", typeof(bool));
                rowSchema = builder.Finish();
            }

            var schema = Schema.Lookup(StoreId);
            if (schema == null)
            {
                var builder = new SchemaBuilder(StoreId);
                builder.SetSchemaName("BimboClubDatumMonitor");
                builder.AddSimpleField("LinkId", typeof(string));
                builder.AddArrayField("Datums", typeof(Entity)).SetSubSchemaGUID(RecordId);
                schema = builder.Finish();
            }

            var data = new Entity(schema);
            data.Set("LinkId", _linkId);
            data.Set<IList<Entity>>("Datums", Records.Select(record =>
            {
                var row = new Entity(rowSchema);
                row.Set("SourceId", record.SourceId);
                row.Set("HostId", record.HostId);
                row.Set("Name", record.Name);
                row.Set("SourceGeometry", record.SourceGeometry);
                row.Set("HostGeometry", record.HostGeometry);
                row.Set("CopiedLevel", record.CopiedLevel);
                return row;
            }).ToList());
            _element = _element ?? DataStorage.Create(document);
            _element.SetEntity(data);
        }
    }
}
