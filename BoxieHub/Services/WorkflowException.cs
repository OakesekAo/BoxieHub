namespace BoxieHub.Services;

/// <summary>A validation message written for the person using the workflow.</summary>
public class WorkflowException(string message) : InvalidOperationException(message);
