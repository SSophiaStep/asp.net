using MediatR;

namespace StayHub.Reviews.Application.Common.Interfaces;

/// <summary>Команда без результату (зміна стану).</summary>
public interface ICommand : IRequest { }

/// <summary>Команда з результатом (наприклад, Id створеного документа).</summary>
public interface ICommand<TResponse> : IRequest<TResponse> { }

/// <summary>Запит лише на читання.</summary>
public interface IQuery<TResponse> : IRequest<TResponse> { }
