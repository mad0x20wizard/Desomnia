namespace MadWizard.Desomnia.Events
{
    /// <summary>
    /// Declares an action handler. A CancellationToken parameter receives the
    /// executing object's lifetime token, cancelled when that object is disposed.
    /// The handler must pass the token to its asynchronous work or check it itself.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public class ActionHandlerAttribute(string name) : Attribute
    {
        public string Name => name;

        public bool Concurrent { get; set; } = false;

        /// <summary>
        /// Run the handler independently of the triggering event. Errors are still
        /// routed through the action error pipeline, but cannot propagate to the
        /// trigger caller after it has returned.
        /// </summary>
        public bool Detached { get; set; } = false;
    }
}
