namespace OnlineContract.Services
{
    /// <summary>
    /// Service for handling forgot-password requests with rate limiting and email sending.
    /// </summary>
    public interface IForgotPasswordService
    {
        /// <summary>
        /// Process a forgot-password request: validate email, check rate limits, create token, send email.
        /// </summary>
        /// <param name="rawEmail">The email address provided by the user.</param>
        /// <param name="ip">The IP address of the requester for rate limiting.</param>
        /// <returns>A tuple containing (HTTP status code, user-friendly message).</returns>
        Task<(int StatusCode, string Message)> HandleAsync(string rawEmail, string ip);
    }
}
