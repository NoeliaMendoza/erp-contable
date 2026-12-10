namespace ERP.BuildingBlocks.Domain;

/// <summary>
/// Operación de negocio para la cual el usuario autenticado carece de un permiso específico adicional (403).
/// </summary>
public sealed class ForbiddenException(string code, string message) : DomainException(code, message);
