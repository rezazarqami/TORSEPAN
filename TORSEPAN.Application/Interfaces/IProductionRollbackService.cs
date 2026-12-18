using TORSEPAN.Domain.Enums;

namespace TORSEPAN.Application.Interfaces;

public interface IProductionRollbackService
{
    Task<bool> RollbackBowlAsync(Guid bowlId, CancellationToken cancellationToken, ProductionStage? expectedStage = null);
    Task<bool> RollbackHandpanAsync(Guid handpanId, CancellationToken cancellationToken);
}
