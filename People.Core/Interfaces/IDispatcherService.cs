using System;
using System.Threading.Tasks;

namespace People.Core.Interfaces;

public interface IDispatcherService
{
    void Enqueue(Action action);
    Task EnqueueAsync(Action action);
}
