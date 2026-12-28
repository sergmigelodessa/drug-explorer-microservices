using DrugExplorer.DrugCatalog.Service.OpenFda.Mappings;
using DrugExplorer.DrugCatalog.Service.OpenFda.Models;

namespace DrugExplorer.Tests.UnitTests;

[TestClass]
public sealed class OpenFdaMapperTests
{
    [TestMethod]
    public void Map_PreservesSourceIdentifiersAndLabelFieldsForCatalogIngestion()
    {
        var mapper = new OpenFdaMapper();
        var candidate = mapper.Map(new OpenFdaDrugDto
        {
            Id = "openfda-id",
            SetId = "set-id",
            EffectiveTime = "20261201",
            Version = "2",
            Purpose = ["Pain relief"],
            OpenFda = new OpenFdaInfo
            {
                BrandName = ["Example"],
                GenericName = ["Aspirin"],
                Manufacturer = ["Example Pharma"]
            }
        });

        Assert.AreEqual("openfda-id", candidate.OpenFdaId);
        Assert.AreEqual("set-id", candidate.SetId);
        Assert.AreEqual("20261201", candidate.EffectiveTime);
        Assert.AreEqual("2", candidate.Version);
        Assert.AreEqual("Pain relief", candidate.Purpose);
    }
}
