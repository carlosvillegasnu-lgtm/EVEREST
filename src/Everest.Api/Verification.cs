using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Everest.Core;

namespace Everest.Api;

public static class Verification
{
	public sealed record Result(string Case, string Quantity, string Theory, double Expected, double Computed, double ErrorPct, bool Pass, string Unit);

	public static async Task<object> Run(EverestService svc)
	{
		return await Task.Run(() =>
		{
			using (Trace.Begin(null, "verificación de solvers"))
			{
				List<Result> results = new List<Result>();
				DesignGraph g = new DesignGraph
				{
					Settings = 
					{
						["voxel_mm"] = "0.5",
						["material"] = "ti64"
					}
				};
				NodeRegistry reg = svc.Registry;
				double num = 113800.0;
				double num2 = 0.342;
				double num3 = 4.43E-09;
				double num4 = 833.3333333333334;
				var anon = new
				{
					id = "a",
					name = "Raíz",
					kind = "fijo",
					seeds = new double[1][] { new double[3] { -50.0, 0.0, 5.0 } }
				};
				Add(new GraphOp[22]
				{
					Node("brep.box", "beam", null, new (string, object)[3]
					{
						("sx", 100),
						("sy", 10),
						("sz", 10)
					}),
					Node("sim.study", "st", new Dictionary<string, object> { ["conditions"] = J(new object[2]
					{
						anon,
						new
						{
							id = "b",
							name = "Punta",
							kind = "fuerza",
							seeds = new double[1][] { new double[3] { 50.0, 0.0, 5.0 } },
							vector = new double[3] { 0.0, 0.0, -100.0 }
						}
					}) }, new (string, object)[4]
					{
						("h", 3),
						("auto", 1),
						("E", num),
						("nu", num2)
					}),
					new ConnectOp("beam", "st", "part"),
					Node("sim.study", "w", new Dictionary<string, object> { ["conditions"] = J(new object[2]
					{
						anon,
						new
						{
							id = "g",
							name = "Peso",
							kind = "gravedad",
							vector = new double[3] { 0.0, 0.0, -1.0 }
						}
					}) }, new (string, object)[5]
					{
						("h", 3),
						("auto", 1),
						("E", num),
						("nu", num2),
						("rho", 4.43)
					}),
					new ConnectOp("beam", "w", "part"),
					Node("sim.study", "mo", new Dictionary<string, object>
					{
						["conditions"] = J(new object[1] { anon }),
						["type"] = "modal"
					}, new (string, object)[6]
					{
						("h", 3),
						("auto", 1),
						("E", num),
						("nu", num2),
						("rho", 4.43),
						("modes", 2)
					}),
					new ConnectOp("beam", "mo", "part"),
					Node("brep.cylinder", "out", null, new (string, object)[2]
					{
						("d", 40),
						("h", 10)
					}),
					Node("brep.cylinder", "in", null, new (string, object)[2]
					{
						("d", 20),
						("h", 10)
					}),
					Node("brep.subtract", "tube", null, Array.Empty<(string, object)>()),
					new ConnectOp("out", "tube", "a"),
					new ConnectOp("in", "tube", "b"),
					Node("brep.box", "cx", null, new (string, object)[5]
					{
						("sx", 50),
						("sy", 100),
						("sz", 30),
						("x", -25),
						("z", -10)
					}),
					Node("brep.box", "cy", null, new (string, object)[5]
					{
						("sx", 100),
						("sy", 50),
						("sz", 30),
						("y", -25),
						("z", -10)
					}),
					Node("brep.subtract", "t1", null, Array.Empty<(string, object)>()),
					new ConnectOp("tube", "t1", "a"),
					new ConnectOp("cx", "t1", "b"),
					Node("brep.subtract", "q", null, Array.Empty<(string, object)>()),
					new ConnectOp("t1", "q", "a"),
					new ConnectOp("cy", "q", "b"),
					Node("sim.study", "lame", new Dictionary<string, object> { ["conditions"] = J(new object[4]
					{
						new
						{
							id = "x",
							name = "Simetría X",
							kind = "rodillo",
							seeds = new double[1][] { new double[3] { 0.0, 15.0, 5.0 } }
						},
						new
						{
							id = "y",
							name = "Simetría Y",
							kind = "rodillo",
							seeds = new double[1][] { new double[3] { 15.0, 0.0, 5.0 } }
						},
						new
						{
							id = "z",
							name = "Base",
							kind = "rodillo",
							seeds = new double[1][] { new double[3] { 10.6, 10.6, 0.0 } }
						},
						new
						{
							id = "p",
							name = "Presión interior",
							kind = "presion",
							seeds = new double[1][] { new double[3] { 7.0711, 7.0711, 5.0 } },
							value = 10.0
						}
					}) }, new (string, object)[4]
					{
						("h", 2),
						("auto", 1),
						("E", num),
						("nu", num2)
					}),
					new ConnectOp("q", "lame", "part")
				});
				var anon2 = new
				{
					id = "g",
					name = "Base",
					kind = "gravedad",
					vector = new double[3] { 0.0, 0.0, 1.0 }
				};
				Add(new GraphOp[7]
				{
					Node("sim.study", "harm", new Dictionary<string, object>
					{
						["conditions"] = J(new object[2] { anon, anon2 }),
						["type"] = "armonica"
					}, new (string, object)[9]
					{
						("h", 3),
						("auto", 1),
						("E", num),
						("nu", num2),
						("rho", 4.43),
						("modes", 6),
						("f_min", 100),
						("f_max", 3000),
						("damping", 2)
					}),
					new ConnectOp("beam", "harm", "part"),
					Node("sim.study", "rnd", new Dictionary<string, object>
					{
						["conditions"] = J(new object[2] { anon, anon2 }),
						["type"] = "aleatoria",
						["psd"] = "20 0.04; 3000 0.04"
					}, new (string, object)[7]
					{
						("h", 3),
						("auto", 1),
						("E", num),
						("nu", num2),
						("rho", 4.43),
						("modes", 6),
						("damping", 2)
					}),
					new ConnectOp("beam", "rnd", "part"),
					Node("brep.box", "col", null, new (string, object)[3]
					{
						("sx", 200),
						("sy", 10),
						("sz", 10)
					}),
					Node("sim.study", "buck", new Dictionary<string, object>
					{
						["type"] = "pandeo",
						["conditions"] = J(new object[2]
						{
							new
							{
								id = "a",
								name = "Base",
								kind = "fijo",
								seeds = new double[1][] { new double[3] { -100.0, 0.0, 5.0 } }
							},
							new
							{
								id = "b",
								name = "Compresión",
								kind = "fuerza",
								seeds = new double[1][] { new double[3] { 100.0, 0.0, 5.0 } },
								vector = new double[3] { -1000.0, 0.0, 0.0 }
							}
						})
					}, new (string, object)[5]
					{
						("h", 3),
						("auto", 1),
						("E", num),
						("nu", num2),
						("modes", 2)
					}),
					new ConnectOp("col", "buck", "part")
				});
				var anon3 = new
				{
					id = "t1",
					name = "Caliente",
					kind = "temperatura",
					seeds = new double[1][] { new double[3] { -50.0, 0.0, 5.0 } },
					value = 100.0
				};
				Add(new GraphOp[8]
				{
					Node("sim.study", "cond", new Dictionary<string, object>
					{
						["type"] = "termica",
						["conditions"] = J(new object[2]
						{
							anon3,
							new
							{
								id = "t2",
								name = "Fría",
								kind = "temperatura",
								seeds = new double[1][] { new double[3] { 50.0, 0.0, 5.0 } },
								value = 0.0
							}
						})
					}, new (string, object)[3]
					{
						("h", 3),
						("auto", 1),
						("k", 6.7)
					}),
					new ConnectOp("beam", "cond", "part"),
					Node("sim.study", "conv", new Dictionary<string, object>
					{
						["type"] = "termica",
						["conditions"] = J(new object[2]
						{
							anon3,
							new
							{
								id = "cv",
								name = "Aire",
								kind = "conveccion",
								seeds = new double[1][] { new double[3] { 50.0, 0.0, 5.0 } },
								value = 500.0,
								value2 = 20.0
							}
						})
					}, new (string, object)[3]
					{
						("h", 3),
						("auto", 1),
						("k", 6.7)
					}),
					new ConnectOp("beam", "conv", "part"),
					Node("sim.study", "trans", new Dictionary<string, object>
					{
						["type"] = "transitoria",
						["conditions"] = J(new object[1] { anon3 })
					}, new (string, object)[8]
					{
						("h", 3),
						("auto", 1),
						("k", 6.7),
						("rho", 4.43),
						("cp", 526),
						("t_end", 1000),
						("steps", 100),
						("t0", 20)
					}),
					new ConnectOp("beam", "trans", "part"),
					Node("sim.study", "thm", new Dictionary<string, object>
					{
						["type"] = "termomecanica",
						["conditions"] = J(new object[6]
						{
							new
							{
								id = "t1",
								name = "T1",
								kind = "temperatura",
								seeds = new double[1][] { new double[3] { -50.0, 0.0, 5.0 } },
								value = 120.0
							},
							new
							{
								id = "t2",
								name = "T2",
								kind = "temperatura",
								seeds = new double[1][] { new double[3] { 50.0, 0.0, 5.0 } },
								value = 120.0
							},
							new
							{
								id = "r0",
								name = "Extremo 1",
								kind = "rodillo",
								seeds = new double[1][] { new double[3] { -50.0, 0.0, 5.0 } }
							},
							new
							{
								id = "r1",
								name = "Extremo 2",
								kind = "rodillo",
								seeds = new double[1][] { new double[3] { 50.0, 0.0, 5.0 } }
							},
							new
							{
								id = "ry",
								name = "Lateral",
								kind = "rodillo",
								seeds = new double[1][] { new double[3] { 0.0, -5.0, 5.0 } }
							},
							new
							{
								id = "rz",
								name = "Base",
								kind = "rodillo",
								seeds = new double[1][] { new double[3] }
							}
						})
					}, new (string, object)[7]
					{
						("h", 3),
						("auto", 1),
						("E", num),
						("nu", num2),
						("k", 6.7),
						("alpha", 8.6),
						("t_ref", 20)
					}),
					new ConnectOp("beam", "thm", "part")
				});
				Add(new GraphOp[3]
				{
					Node("geo.box", "duct", null, new (string, object)[3]
					{
						("sx", 80),
						("sy", 4),
						("sz", 4)
					}),
					Node("sim.study", "flow", new Dictionary<string, object>
					{
						["type"] = "cfd_laminar",
						["conditions"] = J(new object[2]
						{
							new
							{
								id = "i",
								name = "Entrada",
								kind = "entrada",
								seeds = new double[1][] { new double[3] { -40.0, 0.0, 2.0 } },
								value = 0.005
							},
							new
							{
								id = "o",
								name = "Salida",
								kind = "salida",
								seeds = new double[1][] { new double[3] { 40.0, 0.0, 2.0 } },
								value = 0.0
							}
						})
					}, new (string, object)[2]
					{
						("h", 0.4),
						("auto", 1)
					}),
					new ConnectOp("duct", "flow", "part")
				});
				Evaluator evaluator = new Evaluator(reg);
				EvalReport rep = evaluator.Evaluate(g, new EvalContext(g.Settings, svc.Kernel), 1L);
				Res("Viga en voladizo, 100 N en la punta", "Flecha en la punta", "δ = F·L³ / (3·E·I)", 100000000.0 / (3.0 * num * num4), M("st", "max_displacement_mm"), "mm");
				double num5 = num3 * 9806.65 * 100.0;
				Res("Viga en voladizo, peso propio", "Flecha en la punta", "δ = w·L⁴ / (8·E·I)", num5 * 100000000.0 / (8.0 * num * num4), M("w", "max_displacement_mm"), "mm");
				Res("Viga en voladizo, peso propio", "Reacción total", "R = ρ·V·g", num3 * 10000.0 * 9806.65, M("w", "applied_force_n"), "N");
				Res("Viga en voladizo, modal", "Primera frecuencia", "f₁ = 1,875²/(2π)·√(E·I/(ρ·A·L⁴))", 0.5595911689566704 * Math.Sqrt(num * num4 / (num3 * 100.0 * 100000000.0)), M("mo", "freq_1_hz"), "Hz");
				double num6 = 10.0;
				double num7 = 20.0;
				double num8 = 10.0 * (num6 * num6 + num7 * num7) / (num7 * num7 - num6 * num6);
				double num9 = 0.0 - 10.0;
				Res("Tubo de pared gruesa, 10 MPa dentro", "Von Mises en la pared interior", "Lamé: σθ = p·(a²+b²)/(b²−a²), σr = −p", Math.Sqrt(num8 * num8 + num9 * num9 - num8 * num9), M("lame", "max_von_mises_mpa"), "MPa");
				double num10 = 3.5160150108160004 * Math.Sqrt(num * num4 / (num3 * 100.0 * 100000000.0));
				double num11 = 0.02;
				double num12 = 9806.65;
				Res("Voladizo, base a 1 g (ζ = 2 %)", "Flecha relativa en la punta en resonancia", "δ = 1,566·a / (2ζ·ω₁²) (participación del 1.er modo)", 1.566 * num12 / (2.0 * num11 * num10 * num10), M("harm", "max_displacement_mm"), "mm");
				Res("Voladizo, PSD plana 0,04 g²/Hz", "Flecha RMS en la punta", "Miles: δ = 1,566·g·√(S / (8ζ·ω₁³))", 1.566 * num12 * Math.Sqrt(0.04 / (8.0 * num11 * num10 * num10 * num10)), M("rnd", "rms_displacement_mm"), "mm");
				Res("Columna empotrada-libre 200 mm", "Carga crítica de pandeo", "Euler: P = π²·E·I / (4·L²)", 9.869604401089358 * num * num4 / 160000.0, M("buck", "critical_load_n"), "N");
				double num13 = 0.0067;
				double num14 = 100.0;
				double num15 = 100.0;
				Res("Barra, 100 °C y 0 °C en los extremos", "Calor que la atraviesa", "Q = k·A·ΔT / L", num13 * num14 * 100.0 / num15, M("cond", "heat_w@Caliente"), "W");
				double num16 = 0.0005;
				double num17 = 80.0 / (num15 / (num13 * num14) + 1.0 / (num16 * num14));
				Res("Barra, 100 °C y convección 500 W/m²K a 20 °C", "Temperatura del extremo con convección", "T = T∞ + Q/(h·A), Q = ΔT/(L/(kA) + 1/(hA))", 20.0 + num17 / (num16 * num14), M("conv", "min_temperature_c"), "°C");
				double num18 = num13 / 0.00233018;
				double num19 = 0.0;
				for (int i = 0; i < 60; i++)
				{
					num19 += 4.0 / ((double)(2 * i + 1) * Math.PI) * Math.Pow(-1.0, i) * Math.Exp((0.0 - Math.Pow(2 * i + 1, 2.0)) * Math.PI * Math.PI * num18 * 1000.0 / (4.0 * num15 * num15));
				}
				Res("Barra a 20 °C, un extremo a 100 °C, t = 1000 s", "Temperatura del extremo aislado", "Serie de Fourier de la conducción 1D", 20.0 + 80.0 * (1.0 - num19), M("trans", "min_temperature_c"), "°C");
				Res("Barra calentada 100 K con los extremos impedidos", "Tensión axial", "σ = E·α·ΔT", num * 8.6E-06 * 100.0, M("thm", "max_von_mises_mpa"), "MPa");
				double num20 = 0.012475;
				double num21 = 19.96;
				Res("Conducto cuadrado 4 × 4 × 80 mm, agua, Re 20", "Pérdida de carga", "f·Re = 56,91 (Shah) y entrada K = 1,43; tolerancia 5 %", 56.91 / num21 * 80.0 / 4.0 * num20 + 1.43 * num20, M("flow", "pressure_drop_pa"), "Pa", 5.0);
				evaluator.Dispose();
				return new
				{
					Results = results,
					Passed = results.All((Result r) => r.Pass)
				};
				void Add(params GraphOp[] ops)
				{
					for (int j = 0; j < ops.Length; j++)
					{
						ops[j].Apply(g, reg);
					}
				}
				double M(string node, string metric)
				{
					NodeResult nodeResult = rep.For(node);
					NodeStatus status = nodeResult.Status;
					if ((uint)status > 1u)
					{
						throw new InvalidOperationException(node + ": " + nodeResult.Error);
					}
					return nodeResult.Metrics[metric];
				}
				void Res(string c, string q, string theory, double expected, double computed, string unit, double tol = 3.0)
				{
					double num22 = Math.Abs(computed - expected) / Math.Abs(expected) * 100.0;
					results.Add(new Result(c, q, theory, Math.Round(expected, 5), Math.Round(computed, 5), Math.Round(num22, 2), num22 < tol, unit));
				}
			}
		});
		static string J(params object[] o)
		{
			return JsonSerializer.Serialize(o);
		}
		static AddNodeOp Node(string type, string id, Dictionary<string, object>? texts, params (string, object)[] p)
		{
			Dictionary<string, JsonElement> dictionary = p.ToDictionary(((string, object) x) => x.Item1, ((string, object) x) => JsonSerializer.SerializeToElement(x.Item2));
			if (texts != null)
			{
				foreach (var (key, value) in texts)
				{
					dictionary[key] = JsonSerializer.SerializeToElement(value);
				}
			}
			return new AddNodeOp(type, id, null, dictionary);
		}
	}
}
