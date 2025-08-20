// Copyright 2024 NinjaTrader, LLC. All rights reserved.
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.SuperDom;
using NinjaTrader.Gui.Tools;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.Core.FloatingPoint;
using NinjaTrader.NinjaScript.Indicators;
using NinjaTrader.NinjaScript.DrawingTools;
// It's good practice to add the namespace for custom indicators if you know it.
// If OrderFlowVWAP is in a different namespace, you would add it here.
// For example: using NinjaTrader.NinjaScript.Indicators.OrderFlow;

namespace NinjaTrader.NinjaScript.Strategies
{
	/// <summary>
	/// This strategy is a time-based entry system designed to execute a trade at a precise time.
	/// It has been revised to address timing inaccuracies and enhance directional analysis.
	/// Key Improvements:
	/// 1.  Precision Timing: Uses Calculate.OnPriceChange and explicit MST time zone handling to trigger trades at the exact specified second.
	/// 2.  Enhanced Analysis: Incorporates Pre-Market High/Low and a specific VWAP indicator to better gauge market sentiment before entry.
	/// </summary>
	public class TimedEntryStrategy_Revised : Strategy
	{
		// --- STATE & TIMING VARIABLES ---
		private bool tradeExecutedToday 		= false;
		private DateTime entryTargetTime;
		private DateTime lastBarDate 			= DateTime.MinValue.Date;
		private TimeZoneInfo mountainZone;

		// --- PRE-MARKET ANALYSIS VARIABLES ---
		private double premarketHigh 			= 0;
		private double premarketLow 			= 0;
		private bool premarketLevelsCalculated 	= false;
		
		// --- INDICATORS ---
		// The class name must match the name of the indicator file.
		private OrderFlowVWAP vwap;
		private EMA emaFast;
		private EMA emaSlow;
		private EMA ema200;
		private RSI rsi;
		private MACD macd;
		private Bollinger bollinger;
		private ATR atr;
		private ADX adx;
		private Stochastics stoch;
		private CCI cci;
		private MFI mfi;
		private ParabolicSAR psar;
		private SMA sma50;
		
		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = @"Revised strategy with precise timing and enhanced pre-market analysis (VWAP, Pre-Market High/Low) to determine direction at 07:29:56 AM MST.";
				Name = "TimedEntryStrategy_Revised";
				
				Calculate = Calculate.OnPriceChange;
				
				EntriesPerDirection = 1;
				EntryHandling = EntryHandling.AllEntries;
				IsExitOnSessionCloseStrategy = true;
				ExitOnSessionCloseSeconds = 30;
				IsFillLimitOnTouch = false;
				MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;
				OrderFillResolution = OrderFillResolution.Standard;
				Slippage = 0;
				StartBehavior = StartBehavior.WaitUntilFlat;
				TimeInForce = TimeInForce.Gtc;
				TraceOrders = false;
				RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
				StopTargetHandling = StopTargetHandling.PerEntryExecution;
				BarsRequiredToTrade = 50;
				IsInstantiatedOnEachOptimizationIteration = true;
				
				// Default parameters
				TakeProfitTicks = 6;
				StopLossTicks = 128;
				Quantity = 2;
				MinConfidenceScore = 60.0;
			}
			else if (State == State.Configure)
			{
				try
				{
					mountainZone = TimeZoneInfo.FindSystemTimeZoneById("Mountain Standard Time");
				}
				catch (TimeZoneNotFoundException)
				{
					Print("ERROR: 'Mountain Standard Time' zone not found on this system. The strategy will use the PC's local time, which may cause timing issues if it is not MST.");
					mountainZone = TimeZoneInfo.Local;
				}
			}
			else if (State == State.DataLoaded)
			{
				// FIX 1: The error log confirms the indicator MUST take an argument.
				// This tells the indicator to calculate using the closing price of the bars.
				vwap = OrderFlowVWAP(Close); 
				emaFast = EMA(Close, 9);
				emaSlow = EMA(Close, 21);
				ema200 = EMA(Close, 200);
				rsi = RSI(Close, 14, 3);
				macd = MACD(Close, 12, 26, 9);
				bollinger = Bollinger(Close, 2.0, 20);
				atr = ATR(14);
				adx = ADX(14);
				stoch = Stochastics(14, 3, 3);
				cci = CCI(14);
				mfi = MFI(14);
				psar = ParabolicSAR(0.02, 0.2, 0.02);
				sma50 = SMA(Close, 50);
				
				AddChartIndicator(vwap);
				AddChartIndicator(emaFast);
				AddChartIndicator(emaSlow);
				AddChartIndicator(sma50);
			}
		}

		protected override void OnBarUpdate()
		{
			if (CurrentBars[0] < BarsRequiredToTrade)
				return;
				
			if (Time[0].Date != lastBarDate)
			{
				tradeExecutedToday = false;
				premarketLevelsCalculated = false;
				lastBarDate = Time[0].Date;
				
				DateTime today = Time[0].Date;
				entryTargetTime = new DateTime(today.Year, today.Month, today.Day, 7, 29, 56, DateTimeKind.Unspecified);
				
				Print($"New trading day detected: {today.ToShortDateString()}. Target entry time armed for {entryTargetTime:HH:mm:ss} MST.");
			}
			
			DateTime currentTimeMST = GetCurrentTimeInMST();

			DateTime premarketCalcTime = entryTargetTime.AddMinutes(-1); 
			if (currentTimeMST >= premarketCalcTime && !premarketLevelsCalculated)
			{
				CalculatePremarketLevels();
				premarketLevelsCalculated = true;
			}
			
			if (currentTimeMST >= entryTargetTime && !tradeExecutedToday)
			{
				Print($"--- TRIGGER TIME REACHED at {currentTimeMST:HH:mm:ss.fff} MST ---");
				
				DirectionSignal signal = AnalyzeMarketDirection();
				
				Print($"Market Analysis Complete: Direction={signal.Direction}, Confidence={signal.Confidence:F1}%");
				Print($"Signal Breakdown: {signal.BullishSignals} bullish vs {signal.BearishSignals} bearish out of {signal.TotalSignals} total signals.");
				
				if (signal.Confidence >= MinConfidenceScore)
				{
					if (signal.Direction == TradeDirection.Long)
					{
						EnterLong(Quantity, "SmartLongEntry");
						Print($"==> ENTERED LONG at {currentTimeMST:HH:mm:ss.fff} based on {signal.Confidence:F1}% confidence.");
					}
					else
					{
						EnterShort(Quantity, "SmartShortEntry");
						Print($"==> ENTERED SHORT at {currentTimeMST:HH:mm:ss.fff} based on {signal.Confidence:F1}% confidence.");
					}
				}
				else
				{
					Print($"TRADE SKIPPED: Confidence of {signal.Confidence:F1}% was below the minimum threshold of {MinConfidenceScore}%.");
				}
				
				tradeExecutedToday = true;
			}
		}
		
		private void CalculatePremarketLevels()
		{
			// FIX 2: The error log confirms the property is not on the 'Bars' object.
			// This is the correct syntax to get the bars since the session started.
			int barsSinceSessionStart = BarsSinceSession;
			
			if (barsSinceSessionStart > 0)
			{
				premarketHigh = MAX(High, barsSinceSessionStart)[0];
				premarketLow = MIN(Low, barsSinceSessionStart)[0];
				Print($"Premarket levels calculated: High={premarketHigh}, Low={premarketLow}");
			}
			else
			{
				Print("Could not calculate premarket levels: No bars in session yet.");
			}
		}

		private DirectionSignal AnalyzeMarketDirection()
		{
			int bullishSignals = 0;
			int bearishSignals = 0;
			int totalSignals = 0;
			double weightedScore = 0;
			double totalWeight = 0;
			
			Print("=== TECHNICAL ANALYSIS BREAKDOWN ===");

			double vwapWeight = 15;
			totalWeight += vwapWeight;
			totalSignals++;
			
			// The most common plot name for a custom indicator's primary value is "Value".
			if (vwap.Value[0] > 0) 
			{
				if (Close[0] > vwap.Value[0])
				{
					bullishSignals++;
					weightedScore += vwapWeight;
					Print($"VWAP Signal: BULLISH - Price ({Close[0]}) is above VWAP ({vwap.Value[0]:F2})");
				}
				else
				{
					bearishSignals++;
					Print($"VWAP Signal: BEARISH - Price ({Close[0]}) is below VWAP ({vwap.Value[0]:F2})");
				}
			}

			double premarketWeight = 12;
			totalWeight += premarketWeight;
			totalSignals++;
			if (premarketHigh > 0 && premarketLow > 0)
			{
				if (Close[0] > premarketHigh)
				{
					bullishSignals++;
					weightedScore += premarketWeight;
					Print($"Premarket Signal: STRONGLY BULLISH - Price has broken above premarket high of {premarketHigh}");
				}
				else if (Close[0] < premarketLow)
				{
					bearishSignals++;
					Print($"Premarket Signal: STRONGLY BEARISH - Price has broken below premarket low of {premarketLow}");
				}
				else
				{
					Print($"Premarket Signal: NEUTRAL - Price is inside premarket range ({premarketLow} - {premarketHigh})");
				}
			}

			double emaWeight = 15;
			totalWeight += emaWeight;
			totalSignals++;
			if (emaFast[0] > emaSlow[0] && Close[0] > emaFast[0])
			{
				bullishSignals++;
				weightedScore += emaWeight;
				Print($"EMA Signal: BULLISH - Fast EMA above Slow EMA and price above Fast EMA");
			}
			else if (emaFast[0] < emaSlow[0] && Close[0] < emaFast[0])
			{
				bearishSignals++;
				Print($"EMA Signal: BEARISH - Fast EMA below Slow EMA and price below Fast EMA");
			}
			else
			{
				Print($"EMA Signal: NEUTRAL - Mixed signals");
			}
			
			double trendWeight = 10;
			totalWeight += trendWeight;
			totalSignals++;
			if (Close[0] > ema200[0])
			{
				bullishSignals++;
				weightedScore += trendWeight;
				Print($"EMA 200 Signal: BULLISH - Price is above the long-term trend line");
			}
			else if (Close[0] < ema200[0])
			{
				bearishSignals++;
				Print($"EMA 200 Signal: BEARISH - Price is below the long-term trend line");
			}
			
			double rsiWeight = 12;
			totalWeight += rsiWeight;
			totalSignals++;
			double currentRSI = rsi[0];
			if (currentRSI > 55)
			{
				bullishSignals++;
				weightedScore += rsiWeight;
				Print($"RSI Signal: BULLISH - RSI at {currentRSI:F1} (bullish momentum)");
			}
			else if (currentRSI < 45)
			{
				bearishSignals++;
				Print($"RSI Signal: BEARISH - RSI at {currentRSI:F1} (bearish momentum)");
			}
			else
			{
				Print($"RSI Signal: NEUTRAL - RSI at {currentRSI:F1} (indecision)");
			}
			
			double macdWeight = 14;
			totalWeight += macdWeight;
			totalSignals++;
			if (macd.Default[0] > macd.Avg[0] && macd.Default[0] > 0)
			{
				bullishSignals++;
				weightedScore += macdWeight;
				Print($"MACD Signal: BULLISH - MACD line is above signal and positive");
			}
			else if (macd.Default[0] < macd.Avg[0] && macd.Default[0] < 0)
			{
				bearishSignals++;
				Print($"MACD Signal: BEARISH - MACD line is below signal and negative");
			}
			else
			{
				Print($"MACD Signal: NEUTRAL - Mixed signals");
			}
			
			double bbWeight = 8;
			totalWeight += bbWeight;
			totalSignals++;
			if (Close[0] > bollinger.Middle[0])
			{
				bullishSignals++;
				weightedScore += bbWeight;
				Print($"Bollinger Signal: BULLISH - Price is trading in the upper half of the bands");
			}
			else
			{
				bearishSignals++;
				Print($"Bollinger Signal: BEARISH - Price is trading in the lower half of the bands");
			}
			
			double finalConfidence = 0;
			TradeDirection finalDirection = TradeDirection.Long;
			
			if (totalWeight > 0)
			{
				finalConfidence = (weightedScore / totalWeight) * 100.0;
			}
			
			if (finalConfidence >= 50.0)
			{
				finalDirection = TradeDirection.Long;
			}
			else
			{
				finalDirection = TradeDirection.Short;
				finalConfidence = 100.0 - finalConfidence;
			}
			
			double atrPercentage = (atr[0] / Close[0]) * 100;
			if (atrPercentage > 0.2)
			{
				finalConfidence *= 0.85;
				Print($"Volatility Filter Applied: High volatility detected (ATR is {atrPercentage:F2}% of price). Confidence reduced by 15%.");
			}
			
			Print($"=== FINAL ANALYSIS ===");
			Print($"Weighted Bullish Score: {((weightedScore / totalWeight) * 100.0):F1}%");
			Print($"Final Direction: {finalDirection}");
			Print($"Final Confidence: {Math.Min(finalConfidence, 99.0):F1}%");
			
			return new DirectionSignal
			{
				Direction = finalDirection,
				Confidence = Math.Min(finalConfidence, 99.0),
				BullishSignals = bullishSignals,
				BearishSignals = bearishSignals,
				TotalSignals = totalSignals
			};
		}
		
		private DateTime GetCurrentTimeInMST()
		{
			return TimeZoneInfo.ConvertTimeFromUtc(NinjaTrader.Core.Globals.Now, mountainZone);
		}
		
		protected override void OnExecutionUpdate(Cbi.Execution execution, string executionId, double price, int quantity, Cbi.MarketPosition marketPosition, string orderId, DateTime time)
		{
			if (execution.Order != null && (execution.Order.Name == "SmartLongEntry" || execution.Order.Name == "SmartShortEntry"))
			{
				if (Position.MarketPosition == MarketPosition.Long)
				{
					ExitLongStopMarket(0, true, Position.Quantity, Position.AveragePrice - (StopLossTicks * TickSize), "StopLoss", "SmartLongEntry");
					ExitLongLimit(0, true, Position.Quantity, Position.AveragePrice + (TakeProfitTicks * TickSize), "TakeProfit", "SmartLongEntry");
				}
				else if (Position.MarketPosition == MarketPosition.Short)
				{
					ExitShortStopMarket(0, true, Position.Quantity, Position.AveragePrice + (StopLossTicks * TickSize), "StopLoss", "SmartShortEntry");
					ExitShortLimit(0, true, Position.Quantity, Position.AveragePrice - (TakeProfitTicks * TickSize), "TakeProfit", "SmartShortEntry");
				}
			}
		}

		#region Properties
		
		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Take Profit (Ticks)", Description = "The number of ticks for the take profit order.", Order = 1, GroupName = "Strategy Parameters")]
		public int TakeProfitTicks
		{ get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Stop Loss (Ticks)", Description = "The number of ticks for the stop loss order.", Order = 2, GroupName = "Strategy Parameters")]
		public int StopLossTicks
		{ get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Quantity", Description = "The number of contracts to trade per entry.", Order = 3, GroupName = "Strategy Parameters")]
		public int Quantity
		{ get; set; }
		
		[NinjaScriptProperty]
		[Range(50.0, 99.0)]
		[Display(Name = "Min Confidence Score", Description = "The minimum confidence percentage required to place a trade.", Order = 4, GroupName = "Strategy Parameters")]
		public double MinConfidenceScore
		{ get; set; }

		#endregion
	}
	
	public enum TradeDirection
	{
		Long,
		Short
	}
	
	public class DirectionSignal
	{
		public TradeDirection Direction { get; set; }
		public double Confidence { get; set; }
		public int BullishSignals { get; set; }
		public int BearishSignals { get; set; }
		public int TotalSignals { get; set; }
	}
}
