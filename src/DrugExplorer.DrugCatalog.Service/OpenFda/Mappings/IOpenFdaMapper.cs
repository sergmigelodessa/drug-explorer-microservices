using DrugExplorer.Domain.Entities;
using DrugExplorer.Domain.Models;
using DrugExplorer.DrugCatalog.Service.OpenFda.Models;

namespace DrugExplorer.DrugCatalog.Service.OpenFda.Mappings;

public interface IOpenFdaMapper
{
    DrugCandidate Map(OpenFdaDrugDto dto);

    Drug MapToDrug(OpenFdaDrugDto dto);
}
