using System.Text.Json;
using aspnet_postgres_ai.Models;
using aspnet_postgres_ai.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace aspnet_postgres_ai.Controllers
{
    [Route("api/ai")]
    [ApiController]
    [Authorize]
    public class AiController : ControllerBase
    {
        private readonly AiSearchService _aiSearch;
        private readonly AiSummaryService _aiSummary;
        private readonly DataAnalysisService _dataAnalysis;
        private readonly TrafficService _traffic;

        public AiController(
            AiSearchService aiSearch,
            AiSummaryService aiSummary,
            DataAnalysisService dataAnalysis,
            TrafficService traffic)
        {
            _aiSearch = aiSearch;
            _aiSummary = aiSummary;
            _dataAnalysis = dataAnalysis;
            _traffic = traffic;
        }

        [HttpPost("summary")]
        public async Task<IActionResult> Summary([FromBody] JsonElement body, CancellationToken cancellationToken)
        {
            try
            {
                var summary = await _aiSummary.SummarizeAsync(body, cancellationToken);
                return Ok(new { summary });
            }
            catch (AiException ex)
            {
                return StatusCode(ex.StatusCode, new { detail = ex.Message });
            }
        }

        [HttpPost("search")]
        public async Task<IActionResult> Search([FromBody] AiSearchRequest? body, CancellationToken cancellationToken)
        {
            try
            {
                var answer = await _aiSearch.SearchAsync(body?.Query, cancellationToken);
                return Ok(new { search = answer });
            }
            catch (AiException ex)
            {
                return StatusCode(ex.StatusCode, new { detail = ex.Message });
            }
        }

        [HttpPost("data")]
        public Task<IActionResult> Analyze(IFormFile? file, CancellationToken cancellationToken) =>
            RunAnalysisAsync(file, false, cancellationToken);

        [HttpPost("data/deep")]
        public Task<IActionResult> DeepAnalyze(IFormFile? file, CancellationToken cancellationToken) =>
            RunAnalysisAsync(file, true, cancellationToken);

        private async Task<IActionResult> RunAnalysisAsync(
            IFormFile? file, bool deep, CancellationToken cancellationToken)
        {
            try
            {
                var html = await _dataAnalysis.AnalyzeAsync(file, deep, cancellationToken);
                return Ok(new { html });
            }
            catch (AiException ex)
            {
                return StatusCode(ex.StatusCode, new { detail = ex.Message });
            }
        }

        [HttpPost("traffic/cars")]
        public async Task<IActionResult> Traffic(
            [FromBody] TrafficRequest? body, CancellationToken cancellationToken)
        {
            try
            {
                var result = await _traffic.DetectAsync(
                    body?.Url, body?.Conf, body?.VehicleClasses, cancellationToken);
                return Ok(result);
            }
            catch (AiException ex)
            {
                return StatusCode(ex.StatusCode, new { detail = ex.Message });
            }
        }
    }
}
