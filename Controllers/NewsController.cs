using aspnet_postgres_ai.Services;
using Microsoft.AspNetCore.Mvc;

namespace aspnet_postgres_ai.Controllers
{
    [Route("api/news")]
    [ApiController]
    public class NewsController : ControllerBase
    {
        private readonly NewsService _news;

        public NewsController(NewsService news)
        {
            _news = news;
        }

        /// <summary>
        /// Returns the current Bavaria traffic news. Cached for two minutes; pass
        /// <c>force=true</c> to bypass the cache. Upstream failures surface as 502 so
        /// the frontend can show a clear "failed to load news" message.
        /// </summary>
        [HttpGet("")]
        public async Task<IActionResult> Get(
            [FromQuery] bool force = false,
            CancellationToken cancellationToken = default)
        {
            Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
            Response.Headers.Pragma = "no-cache";
            Response.Headers.Expires = "0";

            try
            {
                var data = await _news.GetAsync(force, cancellationToken);
                return Ok(data);
            }
            catch (Exception ex)
            {
                return StatusCode(StatusCodes.Status502BadGateway, new
                {
                    detail = $"Failed to fetch traffic data: {ex.Message}"
                });
            }
        }
    }
}
